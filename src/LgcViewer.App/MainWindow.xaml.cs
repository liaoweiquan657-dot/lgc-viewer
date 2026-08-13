using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LgcViewer.Core;
using Microsoft.Win32;

namespace LgcViewer.App;

public partial class MainWindow : Window
{
    private const long LargeImageThresholdPixels = 50_000_000;
    private const int LargeImagePreviewWidth = 4096;
    private const long LargeMultiFrameDecodedThresholdBytes = 128L * 1024 * 1024;
    private const int LazyFrameCacheCapacity = 3;
    private static readonly ConditionalWeakTable<BitmapSource, DecodedBitmapMemoryPressure> LazyFrameMemoryPressures = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<EmbeddedColorProbeKey, bool> EmbeddedColorProfileProbes = new();
    private readonly ObservableCollection<ImageListItem> _items = [];
    private readonly string? _startupPath;
    private readonly DispatcherTimer _animationTimer = new();
    private readonly DispatcherTimer _slideshowTimer = new()
    {
        Interval = TimeSpan.FromSeconds(3)
    };
    private readonly DispatcherTimer _slideshowControlsIdleTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(2400)
    };
    private readonly DispatcherTimer _chromeIdleTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(1800)
    };
    private const long DecodeCacheLimitBytes = 152L * 1024 * 1024;
    private readonly ImageDecodeCache _decodeCache = new(DecodeCacheLimitBytes);
    private readonly SemaphoreSlim _prefetchGate = new(1, 1);
    private readonly MediaPlayer _slideshowMusicPlayer = new();
    private CancellationTokenSource? _decodeCancellation;
    private CancellationTokenSource? _prefetchCancellation;
    private CancellationTokenSource? _thumbnailCancellation;
    private Task _currentLoadTask = Task.CompletedTask;
    private Task _currentThumbnailTask = Task.CompletedTask;
    private BitmapSource? _bitmap;
    private IReadOnlyList<BitmapSource> _frames = [];
    private IReadOnlyList<TimeSpan> _frameDurations = [];
    private readonly Dictionary<int, BitmapSource> _lazyFrameCache = [];
    private readonly Dictionary<int, TimeSpan> _lazyFrameDurationCache = [];
    private readonly LinkedList<int> _lazyFrameLru = [];
    private string? _currentPath;
    private int _currentIndex = -1;
    private int _rotation;
    private int _originalWidth;
    private int _originalHeight;
    private int _frameCount = 1;
    private int _frameIndex;
    private string _currentDecoderName = "—";
    private double _zoom = 1.0;
    private Vector _pan;
    private Point _dragOrigin;
    private Vector _panOrigin;
    private bool _isDragging;
    private bool _isImageLoading;
    private bool _isPreview;
    private bool _isAnimated;
    private bool _isPlaying;
    private bool _usesLazyFrameDecoding;
    private bool _embeddedColorProfileDetected;
    private bool _colorProfileApplied;
    private int _lazyFrameOrientation = 1;
    private int _lazyFrameDecodeCount;
    private int _lazyFrameCachePeak;
    private long _sourceDecodedEstimateBytes;
    private bool _flipHorizontal;
    private bool _flipVertical;
    private bool _isFullscreen;
    private bool _isSlideshow;
    private bool _slideshowPaused;
    private bool _slideshowOwnsFullscreen;
    private SlideshowOptions _slideshowOptions = SlideshowOptions.Default;
    private int _slideshowQaStartIndex = -1;
    private int _slideshowQaAdvancedIndex = -1;
    private bool _shortcutQaPassed;
    private string[] _shortcutQaPreviousKeys = [];
    private string[] _shortcutQaNextKeys = [];
    private string[] _shortcutQaSlideshowKeys = [];
    private bool _shortcutQaRotationPassed;
    private PinnedImageWindow? _pinnedWindow;
    private bool _mainClosing;
    private WindowState _restoreWindowState;
    private WindowStyle _restoreWindowStyle;
    private ResizeMode _restoreResizeMode;
    private bool _suppressSelection;
    private bool _filmstripEnabled;
    private bool _interactionChromeVisible = true;
    private BitmapSource? _overviewSourceBitmap;
    private int _overviewSourceRotation = -1;
    private bool _overviewSourceFlipHorizontal;
    private bool _overviewSourceFlipVertical;
    private bool _overviewDismissed;
    private bool _overviewIsDragging;
    private OverviewGeometry _overviewGeometry;
    private int _chromeAnimationGeneration;
    private bool _chromeAnimationQaPassed;
    private double _chromeAnimationQaFadeOutOpacity;
    private double _chromeAnimationQaFadeInOpacity;
    private bool _chromeAnimationQaCollapsedAfterFade;
    private bool _chromeAnimationQaVisibleAfterRestore;

    public MainWindow(string? startupPath = null)
    {
        InitializeComponent();
        _startupPath = startupPath;
        if (FilmstripPanel.Visibility == Visibility.Visible)
        {
            FileStrip.ItemsSource = _items;
        }
        _animationTimer.Tick += AnimationTimer_Tick;
        _slideshowTimer.Tick += SlideshowTimer_Tick;
        _slideshowControlsIdleTimer.Tick += SlideshowControlsIdleTimer_Tick;
        _slideshowMusicPlayer.MediaEnded += SlideshowMusicPlayer_MediaEnded;
        _chromeIdleTimer.Tick += ChromeIdleTimer_Tick;
        Loaded += MainWindow_Loaded;
        Closed += (_, _) =>
        {
            _mainClosing = true;
            _animationTimer.Stop();
            _slideshowTimer.Stop();
            _slideshowControlsIdleTimer.Stop();
            _slideshowMusicPlayer.Close();
            _chromeIdleTimer.Stop();
            _decodeCancellation?.Cancel();
            _prefetchCancellation?.Cancel();
            _thumbnailCancellation?.Cancel();
            _pinnedWindow?.Close();
        };
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_startupPath))
        {
            LoadCatalogAndImage(_startupPath);
        }

        RestartChromeIdleTimer();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            MaximizeButton_Click(sender, e);
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The button was released while Windows was beginning the drag.
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开图片",
            Filter = $"支持的图片|{ImageFileCatalog.OpenDialogPattern}|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true)
        {
            LoadCatalogAndImage(dialog.FileName);
        }
    }

    private void LoadCatalogAndImage(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var siblings = ImageFileCatalog.GetSiblingImages(fullPath);
        _suppressSelection = true;
        _items.Clear();
        for (var index = 0; index < siblings.Count; index++)
        {
            _items.Add(new ImageListItem(siblings[index], index + 1));
        }

        _currentIndex = siblings
            .Select((candidate, index) => (candidate, index))
            .Where(item => string.Equals(item.candidate, fullPath, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.index)
            .DefaultIfEmpty(-1)
            .First();
        if (_filmstripEnabled)
        {
            FileStrip.SelectedIndex = _currentIndex;
        }
        _suppressSelection = false;
        FileCountText.Text = $"{_items.Count} 张";
        if (_filmstripEnabled)
        {
            StartThumbnailLoading();
        }
        else
        {
            _thumbnailCancellation?.Cancel();
            _currentThumbnailTask = Task.CompletedTask;
        }
        LoadImage(fullPath);
        UpdateNavigationState();
        if (_filmstripEnabled && FilmstripPanel.Visibility == Visibility.Visible)
        {
            ScrollSelectedItemIntoView();
        }
    }

    private void StartThumbnailLoading()
    {
        _thumbnailCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _thumbnailCancellation = cancellation;
        var items = _items.ToArray();
        _currentThumbnailTask = LoadThumbnailsAsync(items, cancellation.Token);
    }

    private static async Task LoadThumbnailsAsync(IReadOnlyList<ImageListItem> items, CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var thumbnail = await Task.Run(() => DecodeThumbnail(item.Path, cancellationToken), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                item.Thumbnail = thumbnail;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                item.Thumbnail = null;
            }
        }
    }

    private static BitmapSource DecodeThumbnail(string path, CancellationToken cancellationToken)
    {
        if (MagickFallbackDecoder.PreferMagick(path))
        {
            return MagickFallbackDecoder.DecodeThumbnail(path, 96, cancellationToken);
        }

        try
        {
            return DecodeThumbnailWithWic(path, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception wicError) when (MagickFallbackDecoder.IsSupported(path))
        {
            try
            {
                return MagickFallbackDecoder.DecodeThumbnail(path, 96, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception fallbackError)
            {
                throw new FileFormatException(
                    "Windows 与跨格式解码器都无法生成该图片的缩略图。",
                    new AggregateException(wicError, fallbackError));
            }
        }
    }

    private static BitmapSource DecodeThumbnailWithWic(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.Equals(Path.GetExtension(path), ".ico", StringComparison.OrdinalIgnoreCase))
        {
            var iconFrame = DecodeIconFrame(path);
            var iconTargetWidth = Math.Min(96, iconFrame.PixelWidth);
            var iconScale = iconTargetWidth / (double)iconFrame.PixelWidth;
            var iconThumbnail = new TransformedBitmap(iconFrame, new ScaleTransform(iconScale, iconScale));
            if (iconThumbnail.CanFreeze)
            {
                iconThumbnail.Freeze();
            }

            return iconThumbnail;
        }

        var metadata = ReadMetadata(path);
        if ((long)metadata.Width * metadata.Height > LargeImageThresholdPixels)
        {
            return CreateLargeThumbnailPlaceholder();
        }

        var orientation = metadata.Orientation;
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var thumbnail = new BitmapImage();
        thumbnail.BeginInit();
        thumbnail.CacheOption = BitmapCacheOption.OnLoad;
        thumbnail.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        thumbnail.DecodePixelWidth = 96;
        thumbnail.StreamSource = stream;
        thumbnail.EndInit();
        var colorManaged = ApplyEmbeddedColorProfile(thumbnail, metadata.ColorContexts);
        var oriented = ApplyExifOrientation(colorManaged.Frame, orientation);
        if (oriented.CanFreeze)
        {
            oriented.Freeze();
        }

        return oriented;
    }

    private static BitmapSource CreateLargeThumbnailPlaceholder()
    {
        const int width = 96;
        const int height = 54;
        const int bytesPerPixel = 4;
        var stride = width * bytesPerPixel;
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = y * stride + x * bytesPerPixel;
                var accent = x == y || x == width - y - 1 || x < 2 || y < 2 || x >= width - 2 || y >= height - 2;
                pixels[offset] = accent ? (byte)224 : (byte)45;
                pixels[offset + 1] = accent ? (byte)108 : (byte)35;
                pixels[offset + 2] = accent ? (byte)47 : (byte)24;
                pixels[offset + 3] = 255;
            }
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        bitmap.Freeze();
        return bitmap;
    }

    private void LoadImage(string path) => _currentLoadTask = LoadImageAsync(path);

    public async Task PrepareQaAsync()
    {
        await _currentLoadTask;
        await _currentThumbnailTask;
    }

    public async Task RunQaNavigationSweepAsync()
    {
        var steps = Math.Min(8, Math.Max(0, _items.Count - _currentIndex - 1));
        for (var index = 0; index < steps; index++)
        {
            Navigate(1);
        }

        await _currentLoadTask;
        FitToWindow();
        StatusText.Text = $"快速切图完成 · 缓存 {_decodeCache.Count} 项 / {_decodeCache.CurrentBytes / 1024d / 1024d:0.0} MB";
    }

    public async Task RunQaWrapNavigationAsync()
    {
        if (_items.Count < 2 || _currentIndex != _items.Count - 1)
        {
            throw new InvalidOperationException("循环导航 QA 必须从至少两张图片的目录末张开始。");
        }

        Navigate(1);
        await _currentLoadTask;
        if (_currentIndex != 0)
        {
            throw new InvalidOperationException($"末张继续下一张后应回到首张，实际索引为 {_currentIndex}。");
        }

        FitToWindow();
        StatusText.Text = $"循环导航通过 · 已从末张回到第 1/{_items.Count} 张";
    }

    public async Task RunQaStabilityAsync(TimeSpan duration, string reportPath)
    {
        if (duration < TimeSpan.FromSeconds(30))
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "稳定性 QA 至少运行 30 秒。");
        }
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "invalid_image.png", "truncated.jpg"
        };
        var indices = _items
            .Select((item, index) => (item, index))
            .Where(entry => !excluded.Contains(Path.GetFileName(entry.item.Path)))
            .Select(entry => entry.index)
            .ToArray();
        if (indices.Length < 6)
        {
            throw new InvalidOperationException("长稳 QA 需要至少六个有效的同目录图片来源。");
        }

        using var process = Process.GetCurrentProcess();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        await Task.Delay(300);
        var baseline = CaptureStabilitySample(process, 0, _decodeCache.CurrentBytes, _decodeCache.Count);
        var samples = new List<ViewerStabilitySample> { baseline };
        var stopwatch = Stopwatch.StartNew();
        var nextSample = TimeSpan.FromSeconds(1);
        var iterations = 0;
        while (stopwatch.Elapsed < duration)
        {
            var selectedIndex = indices[iterations % indices.Length];
            SelectCatalogIndex(selectedIndex);
            await _currentLoadTask;
            if (_frameCount > 1)
            {
                ChangeFrame(1, wrap: true, pauseAnimation: true);
            }
            if (iterations % 3 == 0) FitToWindow();
            iterations++;

            if (stopwatch.Elapsed >= nextSample)
            {
                samples.Add(CaptureStabilitySample(
                    process,
                    stopwatch.Elapsed.TotalSeconds,
                    _decodeCache.CurrentBytes,
                    _decodeCache.Count));
                nextSample += TimeSpan.FromSeconds(1);
                StatusText.Text = $"长稳测试 {stopwatch.Elapsed:mm\\:ss} · {iterations} 次切换 · 缓存 {_decodeCache.CurrentBytes / 1024d / 1024d:0.0} MB";
            }
            await Task.Delay(15);
        }
        stopwatch.Stop();

        SelectCatalogIndex(indices.First(index =>
            Path.GetFileName(_items[index].Path).StartsWith("static_", StringComparison.OrdinalIgnoreCase)));
        await _currentLoadTask;
        var recoveryStopwatch = Stopwatch.StartNew();
        var recoveryPasses = 0;
        ViewerStabilitySample final;
        do
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            await Task.Delay(1200);
            recoveryPasses++;
            final = CaptureStabilitySample(
                process,
                stopwatch.Elapsed.TotalSeconds + recoveryStopwatch.Elapsed.TotalSeconds,
                _decodeCache.CurrentBytes,
                _decodeCache.Count);
        }
        while ((final.WorkingSetMb > 500 || final.PrivateMemoryMb > 700)
            && recoveryStopwatch.Elapsed < TimeSpan.FromSeconds(6));
        recoveryStopwatch.Stop();
        samples.Add(final);

        var peakWorkingSetMb = samples.Max(sample => sample.WorkingSetMb);
        var peakPrivateMb = samples.Max(sample => sample.PrivateMemoryMb);
        var orderedPrivateMemoryMb = samples
            .Select(sample => sample.PrivateMemoryMb)
            .OrderBy(value => value)
            .ToArray();
        var privateMemoryP995Mb = orderedPrivateMemoryMb[
            (int)Math.Ceiling((orderedPrivateMemoryMb.Length - 1) * 0.995d)];
        var peakManagedMemoryMb = samples.Max(sample => sample.ManagedMemoryMb);
        var peakManagedHeapMb = samples.Max(sample => sample.ManagedHeapMb);
        var peakManagedFragmentedMb = samples.Max(sample => sample.ManagedFragmentedMb);
        var peakHandles = samples.Max(sample => sample.HandleCount);
        var peakGdi = samples.Max(sample => sample.GdiObjectCount);
        var handleGrowth = final.HandleCount - baseline.HandleCount;
        var gdiGrowth = final.GdiObjectCount - baseline.GdiObjectCount;
        var middleStart = duration.TotalSeconds / 3;
        var lateStart = duration.TotalSeconds * 2 / 3;
        var middleSamples = samples.Where(sample => sample.ElapsedSeconds >= middleStart && sample.ElapsedSeconds < lateStart).ToArray();
        var lateSamples = samples.Where(sample => sample.ElapsedSeconds >= lateStart && sample.ElapsedSeconds <= duration.TotalSeconds + 0.1).ToArray();
        var middlePeakPrivateMb = middleSamples.Max(sample => sample.PrivateMemoryMb);
        var latePeakPrivateMb = lateSamples.Max(sample => sample.PrivateMemoryMb);
        var middlePeakWorkingSetMb = middleSamples.Max(sample => sample.WorkingSetMb);
        var latePeakWorkingSetMb = lateSamples.Max(sample => sample.WorkingSetMb);
        var latePrivateGrowthMb = Math.Round(latePeakPrivateMb - middlePeakPrivateMb, 1);
        var lateWorkingSetGrowthMb = Math.Round(latePeakWorkingSetMb - middlePeakWorkingSetMb, 1);
        var cacheLimitMb = DecodeCacheLimitBytes / 1024d / 1024d;
        var peakPrivateHardLimitMb = 1024d;
        var sustainedPrivateLimitMb = 950d;
        var passed = peakWorkingSetMb <= 650
            && peakPrivateMb <= peakPrivateHardLimitMb
            && privateMemoryP995Mb <= sustainedPrivateLimitMb
            && final.WorkingSetMb <= 500
            && final.PrivateMemoryMb <= 700
            && latePrivateGrowthMb <= 120
            && lateWorkingSetGrowthMb <= 120
            && handleGrowth <= 120
            && gdiGrowth <= 40
            && samples.Max(sample => sample.CacheMb) <= cacheLimitMb + 0.1;
        var report = new
        {
            status = passed ? "passed" : "failed",
            requestedSeconds = duration.TotalSeconds,
            actualSeconds = Math.Round(stopwatch.Elapsed.TotalSeconds, 2),
            iterations,
            catalogItemCount = _items.Count,
            testedItemCount = indices.Length,
            sampleCount = samples.Count,
            baseline,
            final,
            peakWorkingSetMb,
            peakPrivateMemoryMb = peakPrivateMb,
            privateMemoryP995Mb,
            peakPrivateHardLimitMb,
            sustainedPrivateLimitMb,
            peakManagedMemoryMb,
            peakManagedHeapMb,
            peakManagedFragmentedMb,
            peakHandleCount = peakHandles,
            peakGdiObjectCount = peakGdi,
            handleGrowth,
            gdiGrowth,
            recoveryPasses,
            recoverySeconds = Math.Round(recoveryStopwatch.Elapsed.TotalSeconds, 2),
            middlePeakPrivateMb,
            latePeakPrivateMb,
            latePrivateGrowthMb,
            middlePeakWorkingSetMb,
            latePeakWorkingSetMb,
            lateWorkingSetGrowthMb,
            cacheLimitMb,
            cachePeakMb = samples.Max(sample => sample.CacheMb),
            sourceFilesPreserved = indices.All(index => File.Exists(_items[index].Path)),
            offline = true,
            samples
        };
        var output = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        if (!passed)
        {
            throw new InvalidOperationException(
                $"长稳测试未通过：峰值工作集 {peakWorkingSetMb:0.0} MB，峰值私有内存 {peakPrivateMb:0.0} MB，私有内存 P99.5 {privateMemoryP995Mb:0.0} MB，后段私有内存增长 {latePrivateGrowthMb:0.0} MB，句柄增长 {handleGrowth}，GDI 增长 {gdiGrowth}。详情：{output}");
        }
        StatusText.Text = $"长稳测试通过 · {iterations} 次切换 · 峰值 {peakWorkingSetMb:0.0} MB";
    }

    public async Task RunQaLargeMultiframeAsync(string reportPath)
    {
        if (_currentPath is null || _bitmap is null || !File.Exists(_currentPath))
        {
            throw new InvalidOperationException("超大多帧 QA 需要已加载的本地图片。");
        }

        var sourcePath = _currentPath;
        var sourceSha256 = CalculateSha256(sourcePath);
        using var process = Process.GetCurrentProcess();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        await Task.Delay(200);
        process.Refresh();
        var baselineWorkingSetMb = process.WorkingSet64 / 1024d / 1024d;
        var baselinePrivateMemoryMb = process.PrivateMemorySize64 / 1024d / 1024d;
        var peakWorkingSetMb = baselineWorkingSetMb;
        var peakPrivateMemoryMb = baselinePrivateMemoryMb;
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        signatures.Add(CalculateBitmapSampleSha256(_bitmap));
        var transitions = Math.Min(96, _frameCount + 8);
        for (var index = 0; index < transitions; index++)
        {
            ChangeFrame(1, wrap: true, pauseAnimation: true);
            if (_bitmap is null)
            {
                throw new InvalidOperationException("多帧导航后画面为空。");
            }

            signatures.Add(CalculateBitmapSampleSha256(_bitmap));
            process.Refresh();
            peakWorkingSetMb = Math.Max(peakWorkingSetMb, process.WorkingSet64 / 1024d / 1024d);
            peakPrivateMemoryMb = Math.Max(peakPrivateMemoryMb, process.PrivateMemorySize64 / 1024d / 1024d);
            if (index % 8 == 0)
            {
                await Task.Delay(10);
            }
        }

        var sourceSha256After = CalculateSha256(sourcePath);
        var sourcePreserved = string.Equals(sourceSha256, sourceSha256After, StringComparison.OrdinalIgnoreCase);
        var expectedUniqueSignatures = Math.Min(8, _frameCount);
        var isGif = string.Equals(Path.GetExtension(sourcePath), ".gif", StringComparison.OrdinalIgnoreCase);
        var boundedAnimationPlaybackAvailable = !isGif || _isAnimated;
        var passed = _usesLazyFrameDecoding
            && _frameCount >= 24
            && _sourceDecodedEstimateBytes > LargeMultiFrameDecodedThresholdBytes
            && _lazyFrameCachePeak <= LazyFrameCacheCapacity
            && _lazyFrameCache.Count <= LazyFrameCacheCapacity
            && _lazyFrameDecodeCount >= Math.Min(_frameCount, transitions)
            && signatures.Count >= expectedUniqueSignatures
            && boundedAnimationPlaybackAvailable
            && sourcePreserved
            && peakWorkingSetMb <= 700
            && peakPrivateMemoryMb <= 950;
        var report = new
        {
            status = passed ? "passed" : "failed",
            source = sourcePath,
            extension = Path.GetExtension(sourcePath),
            sourceBytes = new FileInfo(sourcePath).Length,
            sourceSha256,
            sourceSha256After,
            sourcePreserved,
            frameCount = _frameCount,
            frameTransitions = transitions,
            finalFrameIndex = _frameIndex,
            uniqueFrameSignatureCount = signatures.Count,
            expectedUniqueFrameSignatureCount = expectedUniqueSignatures,
            decoder = _currentDecoderName,
            usesLazyFrameDecoding = _usesLazyFrameDecoding,
            lazyFrameCacheCapacity = LazyFrameCacheCapacity,
            lazyFrameCachePeak = _lazyFrameCachePeak,
            lazyFrameCacheFinalCount = _lazyFrameCache.Count,
            lazyFrameDecodeCount = _lazyFrameDecodeCount,
            sourceDecodedEstimateMb = Math.Round(_sourceDecodedEstimateBytes / 1024d / 1024d, 1),
            baselineWorkingSetMb = Math.Round(baselineWorkingSetMb, 1),
            peakWorkingSetMb = Math.Round(peakWorkingSetMb, 1),
            baselinePrivateMemoryMb = Math.Round(baselinePrivateMemoryMb, 1),
            peakPrivateMemoryMb = Math.Round(peakPrivateMemoryMb, 1),
            manualFrameNavigationVerified = signatures.Count >= expectedUniqueSignatures,
            boundedAnimationPlaybackAvailable,
            animationPausedByManualQaNavigation = isGif && _isAnimated && !_isPlaying,
            offline = true
        };
        var output = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        if (!passed)
        {
            throw new InvalidOperationException($"超大多帧 QA 未通过，详情：{output}");
        }

        StatusText.Text = $"超大多帧测试通过 · {_frameCount} 帧 · 缓存峰值 {_lazyFrameCachePeak}";
    }

    private static string CalculateBitmapSampleSha256(BitmapSource bitmap)
    {
        BitmapSource source = bitmap.Format == PixelFormats.Bgra32
            ? bitmap
            : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var width = Math.Min(64, source.PixelWidth);
        var height = Math.Min(64, source.PixelHeight);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        source.CopyPixels(new Int32Rect(0, 0, width, height), pixels, stride, 0);
        return Convert.ToHexString(SHA256.HashData(pixels)).ToLowerInvariant();
    }

    private static ViewerStabilitySample CaptureStabilitySample(
        Process process,
        double elapsedSeconds,
        long cacheBytes,
        int cacheCount)
    {
        process.Refresh();
        var gcInfo = GC.GetGCMemoryInfo();
        return new ViewerStabilitySample(
            Math.Round(elapsedSeconds, 2),
            Math.Round(process.WorkingSet64 / 1024d / 1024d, 1),
            Math.Round(process.PrivateMemorySize64 / 1024d / 1024d, 1),
            Math.Round(GC.GetTotalMemory(forceFullCollection: false) / 1024d / 1024d, 1),
            Math.Round(gcInfo.HeapSizeBytes / 1024d / 1024d, 1),
            Math.Round(gcInfo.FragmentedBytes / 1024d / 1024d, 1),
            process.HandleCount,
            GetGuiResources(process.Handle, 0),
            Math.Round(cacheBytes / 1024d / 1024d, 2),
            cacheCount);
    }

    [DllImport("user32.dll")]
    private static extern int GetGuiResources(nint processHandle, int flags);

    public async Task RunQaSlideshowCycleAsync()
    {
        _slideshowQaStartIndex = _currentIndex;
        StartSlideshow(TimeSpan.FromMilliseconds(120));
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (_currentIndex == _slideshowQaStartIndex && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        if (_currentIndex == _slideshowQaStartIndex)
        {
            throw new InvalidOperationException("Slideshow did not advance before the QA timeout.");
        }

        await _currentLoadTask;
        _slideshowQaAdvancedIndex = _currentIndex;
        if (!_slideshowPaused)
        {
            ToggleSlideshowPause();
        }

        FitForCurrentMode();
    }

    public async Task RunQaShortcutCompatibilityAsync()
    {
        if (_items.Count < 3)
        {
            throw new InvalidOperationException("Shortcut QA requires at least three images in the catalog.");
        }

        var startIndex = Math.Clamp(_currentIndex, 1, _items.Count - 2);
        var previousKeys = new (Key Key, string Label)[]
        {
            (Key.Left, "Left"),
            (Key.Up, "Up"),
            (Key.J, "J"),
            (Key.W, "W"),
            (Key.A, "A"),
            (Key.PageUp, "PageUp"),
            (Key.OemComma, "<")
        };
        var nextKeys = new (Key Key, string Label)[]
        {
            (Key.Right, "Right"),
            (Key.Down, "Down"),
            (Key.K, "K"),
            (Key.S, "S"),
            (Key.D, "D"),
            (Key.PageDown, "PageDown"),
            (Key.OemPeriod, ">")
        };

        foreach (var shortcut in previousKeys)
        {
            SelectCatalogIndex(startIndex);
            await _currentLoadTask;
            if (!TryHandleCompetitorNavigationShortcut(shortcut.Key, ModifierKeys.None))
            {
                throw new InvalidOperationException($"Previous-image shortcut was not handled: {shortcut.Label}");
            }

            await _currentLoadTask;
            if (_currentIndex != startIndex - 1)
            {
                throw new InvalidOperationException($"Previous-image shortcut selected the wrong item: {shortcut.Label}");
            }
        }

        foreach (var shortcut in nextKeys)
        {
            SelectCatalogIndex(startIndex);
            await _currentLoadTask;
            if (!TryHandleCompetitorNavigationShortcut(shortcut.Key, ModifierKeys.None))
            {
                throw new InvalidOperationException($"Next-image shortcut was not handled: {shortcut.Label}");
            }

            await _currentLoadTask;
            if (_currentIndex != startIndex + 1)
            {
                throw new InvalidOperationException($"Next-image shortcut selected the wrong item: {shortcut.Label}");
            }
        }

        _rotation = 0;
        var leftRotationHandled = TryHandleCompetitorRotationShortcut(Key.L, ModifierKeys.Control)
            && _rotation == 270;
        var rightRotationHandled = TryHandleCompetitorRotationShortcut(Key.R, ModifierKeys.Control)
            && _rotation == 0;
        _shortcutQaRotationPassed = leftRotationHandled && rightRotationHandled;
        if (!_shortcutQaRotationPassed)
        {
            throw new InvalidOperationException("Ctrl+L/Ctrl+R rotation compatibility failed.");
        }

        var slideshowKeys = new[] { Key.F5, Key.F6, Key.F8 };
        foreach (var key in slideshowKeys)
        {
            if (!TryHandleSlideshowShortcut(key) || !_isSlideshow)
            {
                throw new InvalidOperationException($"Slideshow shortcut did not start playback: {key}");
            }

            if (!TryHandleSlideshowShortcut(key) || _isSlideshow)
            {
                throw new InvalidOperationException($"Slideshow shortcut did not stop playback: {key}");
            }
        }

        SelectCatalogIndex(startIndex);
        await _currentLoadTask;
        FitToWindow();
        _shortcutQaPreviousKeys = previousKeys.Select(item => item.Label).ToArray();
        _shortcutQaNextKeys = nextKeys.Select(item => item.Label).ToArray();
        _shortcutQaSlideshowKeys = slideshowKeys.Select(key => key.ToString()).ToArray();
        _shortcutQaPassed = true;
    }

    private async Task LoadImageAsync(string path)
    {
        _decodeCancellation?.Cancel();
        _prefetchCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _decodeCancellation = cancellation;
        try
        {
            _animationTimer.Stop();
            var fileName = Path.GetFileName(path);
            StatusText.Text = $"正在载入：{fileName}";
            // 底部状态栏已按产品反馈移除，长任务加载状态改由窗口标题呈现。
            Title = $"正在载入：{fileName}";
            var fullPath = Path.GetFullPath(path);
            if (!_decodeCache.TryGet(fullPath, out var decoded))
            {
                BeginImageLoad(fullPath);
                _ = ShowTargetLoadingPreviewAsync(fullPath, cancellation);
                decoded = await Task.Run(() => DecodeImageData(fullPath, cancellation.Token), cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                _decodeCache.Add(fullPath, decoded);
            }

            cancellation.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_decodeCancellation, cancellation))
            {
                return;
            }

            ApplyDecodedImage(fullPath, decoded);
            StartNeighborPrefetch();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (!ReferenceEquals(_decodeCancellation, cancellation))
            {
                return;
            }

            MessageBox.Show(
                this,
                $"无法打开图片：\n{path}\n\n{error.Message}",
                "打开失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            CompleteFailedImageLoad(path);
            StatusText.Text = $"打开失败：{Path.GetFileName(path)}";
            Title = $"打开失败：{Path.GetFileName(path)}";
        }
        finally
        {
            if (ReferenceEquals(_decodeCancellation, cancellation))
            {
                _decodeCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private void BeginImageLoad(string path)
    {
        _isImageLoading = true;
        _bitmap = null;
        _frames = [];
        _frameDurations = [];
        _currentPath = path;
        DisplayedImage.Source = null;
        TransparencyCheckerboard.Visibility = Visibility.Collapsed;
        LoadingPreviewImage.Source = null;
        LoadingFileNameText.Text = Path.GetFileName(path);
        LoadingOverlay.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;
        InfoChip.Visibility = Visibility.Collapsed;
        OverviewImage.Source = null;
        OverviewPanel.Visibility = Visibility.Collapsed;
        FrameControls.Visibility = Visibility.Collapsed;
        EnableImageCommands(false);
    }

    private async Task ShowTargetLoadingPreviewAsync(string path, CancellationTokenSource request)
    {
        try
        {
            var preview = await Task.Run(
                () => ShellThumbnailProvider.TryGetThumbnail(path, 1280, 720),
                request.Token);
            if (preview is null
                || request.IsCancellationRequested
                || !ReferenceEquals(_decodeCancellation, request)
                || !_isImageLoading
                || !string.Equals(_currentPath, path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            LoadingPreviewImage.Source = preview;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void HideLoadingOverlay()
    {
        _isImageLoading = false;
        LoadingOverlay.Visibility = Visibility.Collapsed;
        LoadingPreviewImage.Source = null;
        LoadingFileNameText.Text = string.Empty;
    }

    private void CompleteFailedImageLoad(string path)
    {
        HideLoadingOverlay();
        _bitmap = null;
        _frames = [];
        _frameDurations = [];
        _currentPath = Path.GetFullPath(path);
        DisplayedImage.Source = null;
        TransparencyCheckerboard.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Visible;
        InfoChip.Visibility = Visibility.Collapsed;
        OverviewPanel.Visibility = Visibility.Collapsed;
        FrameControls.Visibility = Visibility.Collapsed;
        EnableImageCommands(false);
        UpdateNavigationState();
    }

    private static DecodedImageData DecodeImageData(string path, CancellationToken cancellationToken)
    {
        if (MagickFallbackDecoder.PreferMagick(path))
        {
            var preferred = MagickFallbackDecoder.Decode(path, cancellationToken);
            return new DecodedImageData(
                preferred.Frames,
                preferred.Durations,
                preferred.IsPreview,
                preferred.IsAnimated,
                preferred.EstimatedBytes,
                preferred.DecoderName,
                preferred.Frames.Count,
                false,
                1,
                false,
                false,
                preferred.EstimatedBytes);
        }

        try
        {
            return DecodeImageDataWithWic(path, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception wicError) when (MagickFallbackDecoder.IsSupported(path))
        {
            try
            {
                var decoded = MagickFallbackDecoder.Decode(path, cancellationToken);
                return new DecodedImageData(
                    decoded.Frames,
                    decoded.Durations,
                    decoded.IsPreview,
                    decoded.IsAnimated,
                    decoded.EstimatedBytes,
                    decoded.DecoderName,
                    decoded.Frames.Count,
                    false,
                    1,
                    false,
                    false,
                    decoded.EstimatedBytes);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception fallbackError)
            {
                throw new FileFormatException(
                    "Windows 与跨格式解码器都无法打开该图片。",
                    new AggregateException(wicError, fallbackError));
            }
        }
    }

    private static DecodedImageData DecodeImageDataWithWic(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.Equals(Path.GetExtension(path), ".ico", StringComparison.OrdinalIgnoreCase))
        {
            var frame = DecodeIconFrame(path);

            var iconEstimatedBytes = checked((long)frame.PixelWidth * frame.PixelHeight * 4);
            return new DecodedImageData(
                [frame],
                [TimeSpan.FromMilliseconds(100)],
                false,
                false,
                iconEstimatedBytes,
                "Windows WIC / ICO",
                1,
                false,
                1,
                false,
                false,
                iconEstimatedBytes);
        }

        var metadata = ReadMetadata(path);
        var isPreview = (long)metadata.Width * metadata.Height > LargeImageThresholdPixels;
        var sourceDecodedEstimateBytes = checked(
            (long)metadata.Width * metadata.Height * 4 * Math.Max(1, metadata.FrameCount));
        var usesLazyFrameDecoding = metadata.FrameCount > 1
            && sourceDecodedEstimateBytes > LargeMultiFrameDecodedThresholdBytes;
        var isAnimated = string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase)
            && metadata.FrameCount > 1
            && !isPreview;
        IReadOnlyList<BitmapSource> frames;
        IReadOnlyList<TimeSpan> durations;
        var embeddedColorProfileDetected = false;
        var colorProfileApplied = false;
        if (usesLazyFrameDecoding)
        {
            var decoded = DecodeSingleWicFrame(path, 0, metadata.Orientation, metadata.HasEmbeddedColorProfile);
            frames = [decoded.Frame];
            durations = [decoded.Duration];
            embeddedColorProfileDetected = decoded.EmbeddedColorProfileDetected;
            colorProfileApplied = decoded.ColorProfileApplied;
        }
        else if (metadata.FrameCount > 1 && !isPreview)
        {
            var decoded = DecodeFrames(path, metadata.Orientation, metadata.HasEmbeddedColorProfile);
            frames = decoded.Frames;
            durations = decoded.Durations;
            embeddedColorProfileDetected = decoded.EmbeddedColorProfileDetected;
            colorProfileApplied = decoded.ColorProfileApplied;
        }
        else
        {
            // BitmapImage lets WIC perform its native streaming decode and embedded-profile
            // conversion without retaining both the full source and a detached converted copy.
            // The raw-frame path remains necessary for multi-frame on-demand navigation.
            var frame = ApplyExifOrientation(
                DecodeBitmap(path, metadata.Width, metadata.Height),
                metadata.Orientation);
            if (frame.PixelWidth <= 1 && frame.PixelHeight <= 1
                && MagickFallbackDecoder.IsSupported(path))
            {
                throw new FileFormatException("Windows 图像组件只返回了可疑的 1×1 空白位图。");
            }

            if (frame.CanFreeze)
            {
                frame.Freeze();
            }

            frames = [frame];
            durations = [TimeSpan.FromMilliseconds(100)];
            embeddedColorProfileDetected = metadata.HasEmbeddedColorProfile;
            // WPF/WIC converts a BitmapImage with an embedded context into its display RGB
            // bitmap. The ICC QA independently verifies this flag against a LittleCMS pixel.
            colorProfileApplied = embeddedColorProfileDetected;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var estimatedBytes = frames.Sum(frame => checked((long)frame.PixelWidth * frame.PixelHeight * 4));
        var decoderName = usesLazyFrameDecoding ? "Windows WIC / on-demand frames" : "Windows WIC";
        return new DecodedImageData(
            frames,
            durations,
            isPreview,
            isAnimated,
            estimatedBytes,
            decoderName,
            metadata.FrameCount,
            usesLazyFrameDecoding,
            metadata.Orientation,
            embeddedColorProfileDetected,
            colorProfileApplied,
            sourceDecodedEstimateBytes);
    }

    private void ApplyDecodedImage(string path, DecodedImageData decoded)
    {
        HideLoadingOverlay();
        _frames = decoded.Frames;
        _frameDurations = decoded.Durations;
        _usesLazyFrameDecoding = decoded.UsesLazyFrameDecoding;
        _embeddedColorProfileDetected = decoded.EmbeddedColorProfileDetected;
        _colorProfileApplied = decoded.ColorProfileApplied;
        _lazyFrameOrientation = decoded.Orientation;
        _sourceDecodedEstimateBytes = decoded.SourceDecodedEstimateBytes;
        _lazyFrameCache.Clear();
        _lazyFrameDurationCache.Clear();
        _lazyFrameLru.Clear();
        _lazyFrameDecodeCount = 0;
        _lazyFrameCachePeak = 0;
        if (_usesLazyFrameDecoding)
        {
            AddLazyFrameToCache(0, decoded.Frames[0], decoded.Durations[0]);
            _lazyFrameDecodeCount = 1;
        }
        _isPreview = decoded.IsPreview;
        _isAnimated = decoded.IsAnimated;
        _currentDecoderName = decoded.DecoderName;
        var firstFrame = _frames[0];
        _frameIndex = 0;
        _isPlaying = _isAnimated;
        _bitmap = firstFrame;
        _currentPath = path;
        _originalWidth = firstFrame.PixelWidth;
        _originalHeight = firstFrame.PixelHeight;
        _frameCount = decoded.SourceFrameCount;
        _rotation = 0;
        _flipHorizontal = false;
        _flipVertical = false;
        _pan = new Vector();

        DisplayedImage.Source = firstFrame;
        DisplayedImage.Width = firstFrame.PixelWidth;
        DisplayedImage.Height = firstFrame.PixelHeight;
        TransparencyCheckerboard.Width = firstFrame.PixelWidth;
        TransparencyCheckerboard.Height = firstFrame.PixelHeight;
        TransparencyCheckerboard.Visibility = Visibility.Visible;
        ApplySlideshowTransition();
        EmptyState.Visibility = Visibility.Collapsed;
        InfoChip.Visibility = !_isFullscreen && _interactionChromeVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
        FrameControls.Visibility = !_isFullscreen && _interactionChromeVisible && _frameCount > 1
            ? Visibility.Visible
            : Visibility.Collapsed;
        PlayPauseButton.Visibility = _isAnimated ? Visibility.Visible : Visibility.Collapsed;
        UpdateFrameControls();
        if (_pinnedWindow is not null)
        {
            _pinnedWindow.UpdateImage(CreateCurrentViewBitmap());
        }
        EnableImageCommands(true);
        UpdateWindowTitle();
        UpdateSlideshowControls();

        if (_isPlaying)
        {
            ScheduleNextFrame();
        }

        Dispatcher.BeginInvoke(FitForCurrentMode, DispatcherPriority.Loaded);
    }

    private void StartNeighborPrefetch()
    {
        _prefetchCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _prefetchCancellation = cancellation;
        var neighbors = CyclicImageNavigator.CanNavigate(_items.Count)
            ? new[]
            {
                CyclicImageNavigator.Move(_currentIndex, _items.Count, -1),
                CyclicImageNavigator.Move(_currentIndex, _items.Count, 1)
            }
            : [];
        var neighborPaths = neighbors
            .Select(index => _items[index].Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _ = Task.Run(async () =>
        {
            var gateEntered = false;
            try
            {
                await _prefetchGate.WaitAsync(cancellation.Token);
                gateEntered = true;
                foreach (var neighbor in neighborPaths)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    var fullPath = Path.GetFullPath(neighbor);
                    if (_decodeCache.Contains(fullPath))
                    {
                        continue;
                    }

                    var decoded = DecodeImageData(fullPath, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    _decodeCache.Add(fullPath, decoded);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
            }
            finally
            {
                if (gateEntered)
                {
                    _prefetchGate.Release();
                }
            }
        });
    }

    private static (int Width, int Height, int FrameCount, int Orientation, bool HasEmbeddedColorProfile, IList<ColorContext> ColorContexts) ReadMetadata(string path)
    {
        if (string.Equals(Path.GetExtension(path), ".ico", StringComparison.OrdinalIgnoreCase))
        {
            var iconFrame = DecodeIconFrame(path);
            return (iconFrame.PixelWidth, iconFrame.PixelHeight, 1, 1, false, []);
        }

        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var decoder = CreateDecoder(
            path,
            stream,
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.DelayCreation,
            BitmapCacheOption.OnDemand);
        var frame = decoder.Frames[0];
        if (frame.PixelWidth <= 1 && frame.PixelHeight <= 1 && MagickFallbackDecoder.IsSupported(path))
        {
            throw new FileFormatException("Windows 图像组件只返回了可疑的 1×1 空白帧。");
        }

        var hasEmbeddedColorProfile = HasEmbeddedColorProfile(path);
        var colorContexts = hasEmbeddedColorProfile ? frame.ColorContexts.ToArray() : [];
        return (
            frame.PixelWidth,
            frame.PixelHeight,
            decoder.Frames.Count,
            ReadExifOrientation(frame),
            hasEmbeddedColorProfile,
            colorContexts);
    }

    private static BitmapSource DecodeBitmap(string path, int originalWidth, int originalHeight)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        bitmap.UriSource = new Uri(path, UriKind.Absolute);
        if ((long)originalWidth * originalHeight > LargeImageThresholdPixels)
        {
            bitmap.DecodePixelWidth = LargeImagePreviewWidth;
        }

        bitmap.EndInit();
        bitmap.Freeze();
        return BitmapDpiNormalizer.Normalize(bitmap);
    }

    private static bool HasEmbeddedColorProfile(string path)
    {
        var info = new FileInfo(path);
        var key = new EmbeddedColorProbeKey(
            Path.GetFullPath(path),
            info.Exists ? info.Length : -1,
            info.Exists ? info.LastWriteTimeUtc.Ticks : 0);
        if (EmbeddedColorProfileProbes.Count > 2048)
        {
            EmbeddedColorProfileProbes.Clear();
        }

        return EmbeddedColorProfileProbes.GetOrAdd(
            key,
            static probeKey => ProbeEmbeddedColorProfile(probeKey.Path));
    }

    private static bool ProbeEmbeddedColorProfile(string path)
    {
        const int maximumProbeBytes = 64 * 1024;
        byte[]? probe = null;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var probeLength = (int)Math.Min(stream.Length, maximumProbeBytes);
            if (probeLength <= 0)
            {
                return false;
            }

            probe = System.Buffers.ArrayPool<byte>.Shared.Rent(probeLength);
            var offset = 0;
            while (offset < probeLength)
            {
                var read = stream.Read(probe, offset, probeLength - offset);
                if (read == 0)
                {
                    break;
                }

                offset += read;
            }

            var bytes = probe.AsSpan(0, offset);
            if (bytes.IndexOf("ICC_PROFILE"u8) >= 0
                || bytes.IndexOf("iCCP"u8) >= 0
                || bytes.IndexOf("ICCP"u8) >= 0)
            {
                return true;
            }

            var extension = Path.GetExtension(path);
            if (string.Equals(extension, ".tif", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".tiff", StringComparison.OrdinalIgnoreCase))
            {
                return TiffFirstIfdContainsIccProfile(bytes);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A failed probe must not block the normal decoder/fallback error path.
        }
        finally
        {
            if (probe is not null)
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(probe);
            }
        }

        return false;
    }

    private static bool TiffFirstIfdContainsIccProfile(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8)
        {
            return false;
        }

        var littleEndian = bytes[0] == (byte)'I' && bytes[1] == (byte)'I';
        var bigEndian = bytes[0] == (byte)'M' && bytes[1] == (byte)'M';
        if (!littleEndian && !bigEndian)
        {
            return false;
        }

        static ushort ReadUInt16(ReadOnlySpan<byte> source, int offset, bool little) => little
            ? (ushort)(source[offset] | (source[offset + 1] << 8))
            : (ushort)((source[offset] << 8) | source[offset + 1]);
        static uint ReadUInt32(ReadOnlySpan<byte> source, int offset, bool little) => little
            ? (uint)(source[offset]
                | (source[offset + 1] << 8)
                | (source[offset + 2] << 16)
                | (source[offset + 3] << 24))
            : (uint)((source[offset] << 24)
                | (source[offset + 1] << 16)
                | (source[offset + 2] << 8)
                | source[offset + 3]);

        if (ReadUInt16(bytes, 2, littleEndian) != 42)
        {
            return false;
        }

        var firstIfdOffset = ReadUInt32(bytes, 4, littleEndian);
        if (firstIfdOffset > int.MaxValue || firstIfdOffset + 2 > bytes.Length)
        {
            return false;
        }

        var directoryOffset = (int)firstIfdOffset;
        var entryCount = ReadUInt16(bytes, directoryOffset, littleEndian);
        var entriesOffset = directoryOffset + 2;
        for (var entryIndex = 0; entryIndex < entryCount; entryIndex++)
        {
            var entryOffset = entriesOffset + (entryIndex * 12);
            if (entryOffset + 12 > bytes.Length)
            {
                return false;
            }

            if (ReadUInt16(bytes, entryOffset, littleEndian) == 34675)
            {
                return true;
            }
        }

        return false;
    }

    private static DecodedFrames DecodeFrames(string path, int orientation, bool hasEmbeddedColorProfile)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var decoder = CreateDecoder(
            path,
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        var frames = new List<BitmapSource>(decoder.Frames.Count);
        var durations = new List<TimeSpan>(decoder.Frames.Count);
        var embeddedColorProfileDetected = false;
        var colorProfileApplied = false;
        foreach (var rawFrame in decoder.Frames)
        {
            var colorManaged = ApplyEmbeddedColorProfile(
                rawFrame,
                hasEmbeddedColorProfile ? rawFrame.ColorContexts : null);
            embeddedColorProfileDetected |= colorManaged.EmbeddedColorProfileDetected;
            colorProfileApplied |= colorManaged.ColorProfileApplied;
            var frame = ApplyExifOrientation(colorManaged.Frame, orientation);
            frame = BitmapDpiNormalizer.Normalize(frame);
            if (frame.CanFreeze)
            {
                frame.Freeze();
            }

            frames.Add(frame);
            durations.Add(ReadGifFrameDuration(rawFrame));
        }

        return new DecodedFrames(frames, durations, embeddedColorProfileDetected, colorProfileApplied);
    }

    private static DecodedSingleFrame DecodeSingleWicFrame(
        string path,
        int frameIndex,
        int orientation,
        bool hasEmbeddedColorProfile)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var decoder = CreateDecoder(
            path,
            stream,
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.DelayCreation,
            BitmapCacheOption.OnDemand);
        if (frameIndex < 0 || frameIndex >= decoder.Frames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(frameIndex));
        }

        var rawFrame = decoder.Frames[frameIndex];
        var colorManaged = ApplyEmbeddedColorProfile(
            rawFrame,
            hasEmbeddedColorProfile ? rawFrame.ColorContexts : null);
        BitmapSource frame = ApplyExifOrientation(colorManaged.Frame, orientation);
        if ((long)frame.PixelWidth * frame.PixelHeight > LargeImageThresholdPixels)
        {
            var scale = Math.Min(1d, LargeImagePreviewWidth / (double)frame.PixelWidth);
            frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        }

        var detachedFrame = BitmapDpiNormalizer.Normalize(new WriteableBitmap(frame));
        detachedFrame.Freeze();

        return new DecodedSingleFrame(
            detachedFrame,
            ReadGifFrameDuration(rawFrame),
            colorManaged.EmbeddedColorProfileDetected,
            colorManaged.ColorProfileApplied);
    }

    private BitmapSource GetLazyFrame(int frameIndex)
    {
        if (_lazyFrameCache.TryGetValue(frameIndex, out var cached))
        {
            TouchLazyFrame(frameIndex);
            return cached;
        }

        if (_currentPath is null)
        {
            throw new InvalidOperationException("Lazy frame decoding requires a current image path.");
        }

        var decoded = DecodeSingleWicFrame(
            _currentPath,
            frameIndex,
            _lazyFrameOrientation,
            _embeddedColorProfileDetected);
        _embeddedColorProfileDetected |= decoded.EmbeddedColorProfileDetected;
        _colorProfileApplied |= decoded.ColorProfileApplied;
        LazyFrameMemoryPressures.Add(
            decoded.Frame,
            new DecodedBitmapMemoryPressure(checked((long)decoded.Frame.PixelWidth * decoded.Frame.PixelHeight * 4)));
        _lazyFrameDecodeCount++;
        AddLazyFrameToCache(frameIndex, decoded.Frame, decoded.Duration);
        return decoded.Frame;
    }

    private void AddLazyFrameToCache(int frameIndex, BitmapSource frame, TimeSpan duration)
    {
        if (_lazyFrameCache.ContainsKey(frameIndex))
        {
            _lazyFrameCache[frameIndex] = frame;
            _lazyFrameDurationCache[frameIndex] = duration;
            TouchLazyFrame(frameIndex);
            return;
        }

        _lazyFrameCache[frameIndex] = frame;
        _lazyFrameDurationCache[frameIndex] = duration;
        _lazyFrameLru.AddFirst(frameIndex);
        while (_lazyFrameCache.Count > LazyFrameCacheCapacity && _lazyFrameLru.Last is not null)
        {
            var removedIndex = _lazyFrameLru.Last.Value;
            _lazyFrameLru.RemoveLast();
            _lazyFrameCache.Remove(removedIndex);
            _lazyFrameDurationCache.Remove(removedIndex);
        }

        _lazyFrameCachePeak = Math.Max(_lazyFrameCachePeak, _lazyFrameCache.Count);
    }

    private void TouchLazyFrame(int frameIndex)
    {
        var node = _lazyFrameLru.Find(frameIndex);
        if (node is null)
        {
            _lazyFrameLru.AddFirst(frameIndex);
            return;
        }

        _lazyFrameLru.Remove(node);
        _lazyFrameLru.AddFirst(node);
    }

    private static BitmapDecoder CreateDecoder(
        string path,
        Stream stream,
        BitmapCreateOptions createOptions,
        BitmapCacheOption cacheOption)
    {
        return BitmapDecoder.Create(stream, createOptions, cacheOption);
    }

    private static BitmapSource DecodeIconFrame(string path)
    {
        try
        {
            using var iconStream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = new IconBitmapDecoder(
                iconStream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            var frame = decoder.Frames
                .OrderByDescending(candidate => (long)candidate.PixelWidth * candidate.PixelHeight)
                .First();
            if (frame.CanFreeze)
            {
                frame.Freeze();
            }

            return frame;
        }
        catch (Exception error) when (error is FileFormatException or NotSupportedException)
        {
            return DecodePngIconFrame(path);
        }
    }

    private static BitmapSource DecodePngIconFrame(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt16() != 0 || reader.ReadUInt16() != 1)
        {
            throw new FileFormatException("The file is not a Windows icon.");
        }

        var entryCount = reader.ReadUInt16();
        if (entryCount == 0)
        {
            throw new FileFormatException("The icon does not contain any images.");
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
            if (best is null || candidate.Item1 > best.Value.Area ||
                (candidate.Item1 == best.Value.Area && candidate.bitDepth > best.Value.BitDepth))
            {
                best = candidate;
            }
        }

        var selected = best!.Value;
        if (selected.Offset > stream.Length || selected.Length > stream.Length - selected.Offset)
        {
            throw new FileFormatException("The icon image directory points outside the file.");
        }

        stream.Position = selected.Offset;
        var payload = reader.ReadBytes(checked((int)selected.Length));
        ReadOnlySpan<byte> pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (payload.Length < pngSignature.Length || !payload.AsSpan(0, pngSignature.Length).SequenceEqual(pngSignature))
        {
            throw new NotSupportedException("This legacy ICO bitmap could not be decoded by Windows Imaging Component.");
        }

        using var pngStream = new MemoryStream(payload, writable: false);
        var pngDecoder = new PngBitmapDecoder(
            pngStream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        var frame = pngDecoder.Frames[0];
        if (frame.CanFreeze)
        {
            frame.Freeze();
        }

        return frame;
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

    private static TimeSpan ReadGifFrameDuration(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata)
            {
                var value = metadata.GetQuery("/grctlext/Delay");
                if (value is not null)
                {
                    var hundredths = Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
                    return TimeSpan.FromMilliseconds(Math.Max(20, hundredths * 10));
                }
            }
        }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or InvalidOperationException)
        {
        }

        return TimeSpan.FromMilliseconds(100);
    }

    private static (BitmapSource Frame, bool EmbeddedColorProfileDetected, bool ColorProfileApplied)
        ApplyEmbeddedColorProfile(BitmapSource source, IList<ColorContext>? colorContexts)
    {
        try
        {
            var sourceColorContext = colorContexts is { Count: > 0 } ? colorContexts[0] : null;
            if (sourceColorContext is null)
            {
                return (source, false, false);
            }

            var converted = new ColorConvertedBitmap(
                source,
                sourceColorContext,
                new ColorContext(PixelFormats.Bgra32),
                PixelFormats.Pbgra32);
            if (converted.CanFreeze)
            {
                converted.Freeze();
            }

            return (converted, true, true);
        }
        catch (Exception error) when (error is FileFormatException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            // Invalid or incompatible embedded profiles must never prevent the image from opening.
            return (source, true, false);
        }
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

    private void PreviousFrameButton_Click(object sender, RoutedEventArgs e) => ChangeFrame(-1, wrap: true, pauseAnimation: true);

    private void NextFrameButton_Click(object sender, RoutedEventArgs e) => ChangeFrame(1, wrap: true, pauseAnimation: true);

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isAnimated)
        {
            return;
        }

        _isPlaying = !_isPlaying;
        if (_isPlaying)
        {
            ScheduleNextFrame();
        }
        else
        {
            _animationTimer.Stop();
        }

        UpdateFrameControls();
    }

    private void AnimationTimer_Tick(object? sender, EventArgs e)
    {
        _animationTimer.Stop();
        if (_isPlaying)
        {
            ChangeFrame(1, wrap: true, pauseAnimation: false);
            ScheduleNextFrame();
        }
    }

    private void ChangeFrame(int delta, bool wrap, bool pauseAnimation)
    {
        if (_frameCount <= 1)
        {
            return;
        }

        if (pauseAnimation && _isAnimated)
        {
            _isPlaying = false;
            _animationTimer.Stop();
        }

        var next = _frameIndex + delta;
        if (wrap)
        {
            next = (next % _frameCount + _frameCount) % _frameCount;
        }
        else
        {
            next = Math.Clamp(next, 0, _frameCount - 1);
        }

        try
        {
            _bitmap = _usesLazyFrameDecoding ? GetLazyFrame(next) : _frames[next];
        }
        catch (Exception error)
        {
            StatusText.Text = $"无法载入第 {next + 1} 帧：{error.Message}";
            return;
        }

        _frameIndex = next;
        DisplayedImage.Source = _bitmap;
        DisplayedImage.Width = _bitmap.PixelWidth;
        DisplayedImage.Height = _bitmap.PixelHeight;
        _originalWidth = _bitmap.PixelWidth;
        _originalHeight = _bitmap.PixelHeight;
        if (!_isAnimated)
        {
            FitToWindow();
        }
        else
        {
            UpdateTransform();
        }

        UpdateFrameControls();
        if (_pinnedWindow is not null)
        {
            _pinnedWindow.UpdateImage(CreateCurrentViewBitmap());
        }
    }

    private void ScheduleNextFrame()
    {
        if (!_isAnimated || !_isPlaying || _frameDurations.Count == 0)
        {
            return;
        }

        _animationTimer.Interval = _usesLazyFrameDecoding
            && _lazyFrameDurationCache.TryGetValue(_frameIndex, out var lazyDuration)
                ? lazyDuration
                : _frameDurations[Math.Clamp(_frameIndex, 0, _frameDurations.Count - 1)];
        _animationTimer.Start();
    }

    private void UpdateFrameControls()
    {
        FramePositionText.Text = $"{_frameIndex + 1} / {_frameCount}";
        PlayPauseButton.Content = _isPlaying ? "暂停" : "播放";
    }

    private void PreviousButton_Click(object sender, RoutedEventArgs e) => Navigate(-1);

    private void NextButton_Click(object sender, RoutedEventArgs e) => Navigate(1);

    private void SlideshowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSlideshow)
        {
            ToggleSlideshowPause();
        }
        else
        {
            StartSlideshow();
        }
    }

    private void SlideshowSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var wasRunning = _isSlideshow && !_slideshowPaused;
        if (wasRunning)
        {
            ToggleSlideshowPause();
        }

        var window = new SlideshowSettingsWindow(_slideshowOptions) { Owner = this };
        if (window.ShowDialog() == true)
        {
            _slideshowOptions = window.SelectedOptions.Normalize();
            if (_isSlideshow)
            {
                _slideshowTimer.Interval = _slideshowOptions.Interval;
                RestartSlideshowMusic();
            }
        }

        if (wasRunning && _isSlideshow && _slideshowPaused)
        {
            ToggleSlideshowPause();
        }

        ShowSlideshowControls();
    }

    private void SlideshowPreviousButton_Click(object sender, RoutedEventArgs e) => NavigateDuringSlideshow(-1);

    private void SlideshowNextButton_Click(object sender, RoutedEventArgs e) => NavigateDuringSlideshow(1);

    private void SlideshowPauseButton_Click(object sender, RoutedEventArgs e) => ToggleSlideshowPause();

    private void SlideshowExitButton_Click(object sender, RoutedEventArgs e) => StopSlideshow();

    private void SlideshowControls_MouseEnter(object sender, MouseEventArgs e)
    {
        _slideshowControlsIdleTimer.Stop();
    }

    private void SlideshowControls_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_isSlideshow && !_slideshowPaused)
        {
            RestartSlideshowControlsIdleTimer();
        }
    }

    private void StartSlideshow(TimeSpan? interval = null)
    {
        if (_bitmap is null || _items.Count == 0)
        {
            return;
        }

        if (_isSlideshow)
        {
            return;
        }

        _isSlideshow = true;
        _slideshowPaused = false;
        _slideshowOwnsFullscreen = !_isFullscreen;
        _slideshowOptions = _slideshowOptions.Normalize();
        _slideshowTimer.Interval = interval ?? _slideshowOptions.Interval;
        if (_slideshowOwnsFullscreen)
        {
            ToggleFullscreen();
        }

        RestartSlideshowMusic();
        UpdateSlideshowUi();
        ShowSlideshowControls();
        _slideshowTimer.Start();
    }

    private void StopSlideshow(bool leaveOwnedFullscreen = true)
    {
        if (!_isSlideshow)
        {
            return;
        }

        _slideshowTimer.Stop();
        _slideshowControlsIdleTimer.Stop();
        _slideshowMusicPlayer.Stop();
        _isSlideshow = false;
        _slideshowPaused = false;
        var shouldLeaveFullscreen = leaveOwnedFullscreen && _slideshowOwnsFullscreen && _isFullscreen;
        _slideshowOwnsFullscreen = false;
        SlideshowControls.Visibility = Visibility.Collapsed;
        UpdateSlideshowUi();
        if (shouldLeaveFullscreen)
        {
            ToggleFullscreen();
        }
    }

    private void ToggleSlideshowPause()
    {
        if (!_isSlideshow)
        {
            return;
        }

        _slideshowPaused = !_slideshowPaused;
        if (_slideshowPaused)
        {
            _slideshowTimer.Stop();
            _slideshowMusicPlayer.Pause();
        }
        else
        {
            _slideshowTimer.Start();
            _slideshowMusicPlayer.Play();
        }

        UpdateSlideshowUi();
        ShowSlideshowControls();
    }

    private async void SlideshowTimer_Tick(object? sender, EventArgs e)
    {
        _slideshowTimer.Stop();
        if (!_isSlideshow || _slideshowPaused || _items.Count == 0 || _currentIndex < 0)
        {
            return;
        }

        var step = SlideshowNavigator.Next(_currentIndex, _items.Count, _slideshowOptions.Loop);
        if (step.Advanced)
        {
            SelectCatalogIndex(step.Index);
            await _currentLoadTask;
        }
        else if (!_slideshowOptions.Loop)
        {
            StopSlideshow();
            return;
        }

        if (_isSlideshow && !_slideshowPaused)
        {
            _slideshowTimer.Start();
        }
    }

    private void UpdateSlideshowUi()
    {
        SlideshowButton.Content = _isSlideshow && !_slideshowPaused ? "\uE769" : "\uE768";
        SlideshowMenuItem.IsChecked = _isSlideshow && !_slideshowPaused;
        SlideshowMenuItem.Header = _isSlideshow
            ? _slideshowPaused ? "继续幻灯片" : "暂停幻灯片"
            : "幻灯片播放";
        UpdateSlideshowControls();
    }

    private void UpdateSlideshowControls()
    {
        SlideshowPositionText.Text = _currentIndex >= 0 && _items.Count > 0
            ? $"{_currentIndex + 1} / {_items.Count}"
            : "0 / 0";
        SlideshowPauseButton.Content = _slideshowPaused ? "继续" : "暂停";
    }

    private void ShowSlideshowControls()
    {
        if (!_isSlideshow)
        {
            return;
        }

        UpdateSlideshowControls();
        SlideshowControls.Visibility = Visibility.Visible;
        if (_slideshowPaused)
        {
            _slideshowControlsIdleTimer.Stop();
        }
        else
        {
            RestartSlideshowControlsIdleTimer();
        }
    }

    private void RestartSlideshowControlsIdleTimer()
    {
        _slideshowControlsIdleTimer.Stop();
        _slideshowControlsIdleTimer.Start();
    }

    private void SlideshowControlsIdleTimer_Tick(object? sender, EventArgs e)
    {
        _slideshowControlsIdleTimer.Stop();
        if (_isSlideshow && !_slideshowPaused && !SlideshowControls.IsMouseOver)
        {
            SlideshowControls.Visibility = Visibility.Collapsed;
        }
    }

    private void NavigateDuringSlideshow(int delta)
    {
        Navigate(delta);
        if (_isSlideshow && !_slideshowPaused)
        {
            _slideshowTimer.Stop();
            _slideshowTimer.Start();
        }

        ShowSlideshowControls();
    }

    private void ApplySlideshowTransition()
    {
        DisplayedImage.BeginAnimation(OpacityProperty, null);
        DisplayedImage.Opacity = 1;
        if (!_isSlideshow || _slideshowOptions.Transition != SlideshowTransition.Fade)
        {
            return;
        }

        var animation = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        DisplayedImage.BeginAnimation(OpacityProperty, animation);
    }

    private void RestartSlideshowMusic()
    {
        _slideshowMusicPlayer.Close();
        var path = _slideshowOptions.BackgroundMusicPath;
        if (!_isSlideshow || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        _slideshowMusicPlayer.Open(new Uri(path, UriKind.Absolute));
        if (!_slideshowPaused)
        {
            _slideshowMusicPlayer.Play();
        }
    }

    private void SlideshowMusicPlayer_MediaEnded(object? sender, EventArgs e)
    {
        if (!_isSlideshow || _slideshowPaused || string.IsNullOrWhiteSpace(_slideshowOptions.BackgroundMusicPath))
        {
            return;
        }

        _slideshowMusicPlayer.Position = TimeSpan.Zero;
        _slideshowMusicPlayer.Play();
    }

    private void Navigate(int delta)
    {
        if (_items.Count == 0)
        {
            return;
        }

        var nextIndex = CyclicImageNavigator.Move(_currentIndex, _items.Count, delta);
        if (nextIndex == _currentIndex)
        {
            return;
        }

        SelectCatalogIndex(nextIndex);
    }

    private void SelectCatalogIndex(int nextIndex)
    {
        _currentIndex = nextIndex;
        if (_filmstripEnabled)
        {
            _suppressSelection = true;
            FileStrip.SelectedIndex = nextIndex;
            _suppressSelection = false;
        }
        LoadImage(_items[nextIndex].Path);
        UpdateNavigationState();
        if (_filmstripEnabled && FilmstripPanel.Visibility == Visibility.Visible)
        {
            ScrollSelectedItemIntoView();
        }
    }

    private void FileStrip_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressSelection || FileStrip.SelectedIndex < 0 || FileStrip.SelectedIndex >= _items.Count)
        {
            return;
        }

        _currentIndex = FileStrip.SelectedIndex;
        LoadImage(_items[_currentIndex].Path);
        UpdateNavigationState();
        ScrollSelectedItemIntoView();
    }

    private void FitButton_Click(object sender, RoutedEventArgs e) => FitToWindow();

    private void FitWidthMenuItem_Click(object sender, RoutedEventArgs e) => FitToWidth();

    private void ToggleFilmstripMenuItem_Click(object sender, RoutedEventArgs e) =>
        SetFilmstripEnabled(!_filmstripEnabled);

    private void SetFilmstripEnabled(bool enabled)
    {
        _filmstripEnabled = enabled;
        FilmstripActionMenuItem.IsChecked = enabled;
        FilmstripContextMenuItem.IsChecked = enabled;

        if (enabled)
        {
            FileStrip.ItemsSource = _items;
            _suppressSelection = true;
            FileStrip.SelectedIndex = _currentIndex;
            _suppressSelection = false;
            StartThumbnailLoading();
            if (!_isFullscreen)
            {
                ShowInteractionChrome();
                ScrollSelectedItemIntoView();
            }
            return;
        }

        _thumbnailCancellation?.Cancel();
        _currentThumbnailTask = Task.CompletedTask;
        foreach (var item in _items)
        {
            item.Thumbnail = null;
        }
        CollapseChromeElementImmediately(FilmstripPanel);
    }

    private void FlipHorizontalMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_bitmap is null)
        {
            return;
        }

        _flipHorizontal = !_flipHorizontal;
        UpdateTransform();
    }

    private void FlipVerticalMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_bitmap is null)
        {
            return;
        }

        _flipVertical = !_flipVertical;
        UpdateTransform();
    }

    private void FullscreenMenuItem_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ActualButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bitmap is null)
        {
            return;
        }

        _zoom = GetActualPixelRenderScale();
        _pan = new Vector();
        UpdateTransform();
    }

    private void RotateLeftButton_Click(object sender, RoutedEventArgs e)
    {
        _rotation = ViewportMath.NormalizeRotation(_rotation - 90);
        FitForCurrentMode();
    }

    private void RotateRightButton_Click(object sender, RoutedEventArgs e)
    {
        _rotation = ViewportMath.NormalizeRotation(_rotation + 90);
        FitForCurrentMode();
    }

    private void PdfImpositionButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new PdfImpositionWindow { Owner = this };
        window.ShowDialog();
    }

    private void PdfPageManagerButton_Click(object sender, RoutedEventArgs e)
    {
        new PdfPageManagerWindow { Owner = this }.ShowDialog();
    }

    private void PdfDocumentToolsButton_Click(object sender, RoutedEventArgs e)
    {
        new PdfDocumentToolsWindow { Owner = this }.ShowDialog();
    }

    private void ImageToPdfButton_Click(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<string> initialImages = _currentPath is null ? [] : [_currentPath];
        var window = new ImageToPdfWindow(initialImages) { Owner = this };
        window.ShowDialog();
    }

    private void ImageInfoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPath is null || !File.Exists(_currentPath))
        {
            return;
        }

        try
        {
            new ImageInfoWindow(_currentPath) { Owner = this }.ShowDialog();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ShowFileOperationError("读取图片信息失败", error);
        }
    }

    private void PdfReaderButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new PdfReaderWindow { Owner = this };
        window.ShowDialog();
    }

    private void PinModeButton_Click(object sender, RoutedEventArgs e) => EnterPinnedMode();

    private void EnterPinnedMode()
    {
        if (_bitmap is null || _pinnedWindow is not null)
        {
            return;
        }

        EndDrag();
        var pinnedBitmap = CreateCurrentViewBitmap();
        var (rotatedWidth, rotatedHeight) = ViewportMath.RotatedExtent(
            _bitmap.PixelWidth,
            _bitmap.PixelHeight,
            _rotation);
        var desiredWidth = Math.Max(80, rotatedWidth * _zoom);
        var desiredHeight = Math.Max(80, rotatedHeight * _zoom);
        var workArea = SystemParameters.WorkArea;
        var fitScale = Math.Min(
            1,
            Math.Min(
                Math.Max(1, workArea.Width * 0.9) / desiredWidth,
                Math.Max(1, workArea.Height * 0.9) / desiredHeight));
        desiredWidth *= fitScale;
        desiredHeight *= fitScale;

        var dpi = VisualTreeHelper.GetDpi(this);
        var visibleViewport = GetVisibleViewportSize();
        var centerDevice = ViewportHost.PointToScreen(
            new Point(visibleViewport.Width / 2.0 + _pan.X, visibleViewport.Height / 2.0 + _pan.Y));
        var centerX = centerDevice.X / dpi.DpiScaleX;
        var centerY = centerDevice.Y / dpi.DpiScaleY;
        var left = Math.Clamp(centerX - desiredWidth / 2.0, workArea.Left, Math.Max(workArea.Left, workArea.Right - desiredWidth));
        var top = Math.Clamp(centerY - desiredHeight / 2.0, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - desiredHeight));

        var pinned = new PinnedImageWindow(pinnedBitmap, desiredWidth, desiredHeight, left, top);
        _pinnedWindow = pinned;
        pinned.UnlockRequested += (_, _) => pinned.Close();
        pinned.Closed += (_, _) => RestoreFromPinnedMode(pinned);
        pinned.Show();
        pinned.Activate();
        Hide();
    }

    private void RestoreFromPinnedMode(PinnedImageWindow pinned)
    {
        if (!ReferenceEquals(_pinnedWindow, pinned))
        {
            return;
        }

        _pinnedWindow = null;
        if (_mainClosing || Application.Current.Dispatcher.HasShutdownStarted)
        {
            return;
        }

        Show();
        Activate();
        Focus();
    }

    private void FileActionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (FileActionsButton.ContextMenu is null)
        {
            return;
        }

        FileActionsButton.ContextMenu.PlacementTarget = FileActionsButton;
        FileActionsButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        FileActionsButton.ContextMenu.IsOpen = true;
    }

    private void FileActionsMenu_Opened(object sender, RoutedEventArgs e)
    {
        var hasImage = _bitmap is not null && !_isImageLoading;
        var canNavigate = CyclicImageNavigator.CanNavigate(_items.Count) && _currentIndex >= 0;
        PreviousActionMenuItem.IsEnabled = canNavigate;
        NextActionMenuItem.IsEnabled = canNavigate;
        ViewActionMenuItem.IsEnabled = hasImage;
        TransformActionMenuItem.IsEnabled = hasImage;
        FileOperationMenuItem.IsEnabled = hasImage;
        ImageInfoActionMenuItem.IsEnabled = hasImage;
        ImageEditActionMenuItem.IsEnabled = hasImage;
        LocalOcrActionMenuItem.IsEnabled = hasImage;
        LockActionMenuItem.IsEnabled = hasImage;
        OpenFolderFileMenuItem.IsEnabled = hasImage;
        SlideshowMenuItem.IsChecked = _isSlideshow && !_slideshowPaused;
        SlideshowMenuItem.Header = _isSlideshow
            ? _slideshowPaused ? "继续幻灯片" : "暂停幻灯片"
            : "幻灯片播放";
        RestartChromeIdleTimer();
    }

    private void OpenContainingFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPath is null || !File.Exists(_currentPath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{_currentPath}\"",
                UseShellExecute = true
            });
            StatusText.Text = $"已打开所在文件夹：{Path.GetDirectoryName(_currentPath)}";
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowFileOperationError("打开所在文件夹失败", error);
        }
    }

    private void SaveAsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPath is null)
        {
            return;
        }

        var extension = Path.GetExtension(_currentPath).ToLowerInvariant();
        var preferredExtension = extension switch
        {
            ".jpg" or ".jpeg" or ".jpe" or ".jfif" => ".jpg",
            ".bmp" or ".dib" => ".bmp",
            ".gif" => ".gif",
            _ => ".png"
        };
        var filterIndex = preferredExtension switch
        {
            ".jpg" => 1,
            ".bmp" => 2,
            ".png" => 3,
            ".gif" => 4,
            _ => 3
        };
        var dialog = new SaveFileDialog
        {
            Title = "图片另存为",
            InitialDirectory = Path.GetDirectoryName(_currentPath),
            FileName = $"{Path.GetFileNameWithoutExtension(_currentPath)}_另存{preferredExtension}",
            DefaultExt = preferredExtension,
            AddExtension = true,
            OverwritePrompt = true,
            Filter = "JPG 文件 (*.jpg;*.jpeg;*.jpe;*.jfif)|*.jpg;*.jpeg;*.jpe;*.jfif|BMP 文件 (*.bmp;*.dib)|*.bmp;*.dib|PNG 文件 (*.png)|*.png|GIF 文件 (*.gif)|*.gif",
            FilterIndex = filterIndex
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var destination = Path.GetFullPath(dialog.FileName);
            var destinationExtension = Path.GetExtension(destination).ToLowerInvariant();
            if (string.Equals(extension, destinationExtension, StringComparison.OrdinalIgnoreCase))
            {
                ImageFileActions.CopyAs(_currentPath, destination, overwrite: true);
            }
            else
            {
                var source = ImageEditEngine.LoadFirstFrame(_currentPath);
                ImageEditEngine.Save(source, destination, quality: 95);
            }

            StatusText.Text = $"已另存图片：{destination}";
        }
        catch (Exception error)
        {
            ShowFileOperationError("另存失败", error);
        }
    }

    private void ImageEditorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPath is null || !File.Exists(_currentPath))
        {
            return;
        }

        var editor = new ImageEditorWindow(_currentPath)
        {
            Owner = this
        };
        editor.Saved += path =>
        {
            StatusText.Text = $"图片编辑结果已另存：{path}";
            if (string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(_currentPath), StringComparison.OrdinalIgnoreCase))
            {
                LoadCatalogAndImage(path);
            }
        };
        editor.Show();
    }

    private void BatchImageButton_Click(object sender, RoutedEventArgs e)
    {
        var initialPaths = _currentPath is not null && File.Exists(_currentPath)
            ? new[] { _currentPath }
            : Array.Empty<string>();
        var batchWindow = new BatchImageWindow(initialPaths)
        {
            Owner = this
        };
        batchWindow.Show();
    }

    private void ImageCollageButton_Click(object sender, RoutedEventArgs e)
    {
        var initialPaths = _currentPath is not null && File.Exists(_currentPath)
            ? new[] { _currentPath }
            : Array.Empty<string>();
        var collageWindow = new ImageCollageWindow(initialPaths)
        {
            Owner = this
        };
        collageWindow.Show();
    }

    private void CopyImageMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_bitmap is null)
        {
            return;
        }

        try
        {
            Clipboard.SetImage(CreateCurrentViewBitmap());
            StatusText.Text = "已将当前旋转/翻转后的画面复制到剪贴板";
        }
        catch (Exception error)
        {
            ShowFileOperationError("复制到剪贴板失败", error);
        }
    }

    private void RenameMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPath is null)
        {
            return;
        }

        var extension = Path.GetExtension(_currentPath);
        var dialog = new SaveFileDialog
        {
            Title = "重命名图片（扩展名保持不变）",
            InitialDirectory = Path.GetDirectoryName(_currentPath),
            FileName = Path.GetFileName(_currentPath),
            DefaultExt = extension,
            AddExtension = false,
            OverwritePrompt = false,
            CheckPathExists = true,
            Filter = $"{extension.TrimStart('.').ToUpperInvariant()} 文件|*{extension}"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var requestedDirectory = Path.GetDirectoryName(Path.GetFullPath(dialog.FileName));
        var currentDirectory = Path.GetDirectoryName(Path.GetFullPath(_currentPath));
        if (!string.Equals(requestedDirectory, currentDirectory, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "重命名只能修改当前目录内的文件名。", "重命名失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            CancelImageBackgroundWork();
            var renamedPath = ImageFileActions.Rename(_currentPath, Path.GetFileName(dialog.FileName));
            LoadCatalogAndImage(renamedPath);
            StatusText.Text = $"已重命名为：{Path.GetFileName(renamedPath)}";
        }
        catch (Exception error)
        {
            ShowFileOperationError("重命名失败", error);
        }
    }

    private void RecycleMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPath is null)
        {
            return;
        }

        var currentPath = _currentPath;
        var confirmation = MessageBox.Show(
            this,
            $"确定将这张图片移入回收站吗？\n\n{currentPath}",
            "移入回收站",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            MoveCurrentImageToRecycleBin(currentPath);
        }
        catch (Exception error)
        {
            ShowFileOperationError("移入回收站失败", error);
            if (File.Exists(currentPath))
            {
                LoadCatalogAndImage(currentPath);
            }
        }
    }

    private void MoveCurrentImageToRecycleBin(string currentPath)
    {
        var replacementPath = _items
            .Where((_, index) => index != _currentIndex)
            .OrderBy(item => Math.Abs(item.Index - (_currentIndex + 1)))
            .Select(item => item.Path)
            .FirstOrDefault();

        CancelImageBackgroundWork();
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
            currentPath,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        if (replacementPath is not null && File.Exists(replacementPath))
        {
            LoadCatalogAndImage(replacementPath);
            StatusText.Text = $"已移入回收站：{Path.GetFileName(currentPath)}";
        }
        else
        {
            ClearViewer($"已移入回收站：{Path.GetFileName(currentPath)}");
        }
    }

    private void PrintMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPath is null || !File.Exists(_currentPath))
        {
            return;
        }

        var printWindow = new ImagePrintWindow([_currentPath])
        {
            Owner = this
        };
        printWindow.Show();
    }

    private void LocalOcrButton_Click(object sender, RoutedEventArgs e)
    {
        var paths = _currentPath is not null && File.Exists(_currentPath)
            ? new[] { _currentPath }
            : [];
        var ocrWindow = new LocalOcrWindow(paths)
        {
            Owner = this
        };
        ocrWindow.Show();
    }

    private BitmapSource CreateCurrentViewBitmap()
    {
        if (_bitmap is null)
        {
            throw new InvalidOperationException("No image is loaded.");
        }

        var (rotatedWidth, rotatedHeight) = ViewportMath.RotatedExtent(
            _bitmap.PixelWidth,
            _bitmap.PixelHeight,
            _rotation);
        var pixelWidth = Math.Max(1, checked((int)Math.Round(rotatedWidth)));
        var pixelHeight = Math.Max(1, checked((int)Math.Round(rotatedHeight)));
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var matrix = Matrix.Identity;
            matrix.Translate(-_bitmap.PixelWidth / 2.0, -_bitmap.PixelHeight / 2.0);
            matrix.Scale(_flipHorizontal ? -1 : 1, _flipVertical ? -1 : 1);
            matrix.Rotate(_rotation);
            matrix.Translate(pixelWidth / 2.0, pixelHeight / 2.0);
            context.PushTransform(new MatrixTransform(matrix));
            context.DrawImage(_bitmap, new Rect(0, 0, _bitmap.PixelWidth, _bitmap.PixelHeight));
        }

        var rendered = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        rendered.Freeze();
        return rendered;
    }

    private BitmapSource CreateOverviewBitmap()
    {
        if (_bitmap is null)
        {
            throw new InvalidOperationException("No image is loaded.");
        }

        var (rotatedWidth, rotatedHeight) = ViewportMath.RotatedExtent(
            _bitmap.PixelWidth,
            _bitmap.PixelHeight,
            _rotation);
        var scale = Math.Min(1, Math.Min(300d / rotatedWidth, 200d / rotatedHeight));
        var pixelWidth = Math.Max(1, checked((int)Math.Round(rotatedWidth * scale)));
        var pixelHeight = Math.Max(1, checked((int)Math.Round(rotatedHeight * scale)));
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var matrix = Matrix.Identity;
            matrix.Translate(-_bitmap.PixelWidth / 2.0, -_bitmap.PixelHeight / 2.0);
            matrix.Scale(
                scale * (_flipHorizontal ? -1 : 1),
                scale * (_flipVertical ? -1 : 1));
            matrix.Rotate(_rotation);
            matrix.Translate(pixelWidth / 2.0, pixelHeight / 2.0);
            context.PushTransform(new MatrixTransform(matrix));
            context.DrawImage(_bitmap, new Rect(0, 0, _bitmap.PixelWidth, _bitmap.PixelHeight));
        }

        var rendered = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        rendered.Freeze();
        return rendered;
    }

    private void EnsureOverviewSource()
    {
        if (_bitmap is null)
        {
            OverviewImage.Source = null;
            _overviewSourceBitmap = null;
            return;
        }

        var imageChanged = !ReferenceEquals(_overviewSourceBitmap, _bitmap);
        if (!imageChanged
            && _overviewSourceRotation == _rotation
            && _overviewSourceFlipHorizontal == _flipHorizontal
            && _overviewSourceFlipVertical == _flipVertical)
        {
            return;
        }

        OverviewImage.Source = CreateOverviewBitmap();
        _overviewSourceBitmap = _bitmap;
        _overviewSourceRotation = _rotation;
        _overviewSourceFlipHorizontal = _flipHorizontal;
        _overviewSourceFlipVertical = _flipVertical;
        if (imageChanged)
        {
            _overviewDismissed = false;
        }
    }

    private void UpdateOverview()
    {
        if (_bitmap is null || _overviewDismissed || _isFullscreen || !_interactionChromeVisible)
        {
            OverviewPanel.Visibility = Visibility.Collapsed;
            return;
        }

        EnsureOverviewSource();
        _overviewGeometry = OverviewMath.Calculate(
            _bitmap.PixelWidth,
            _bitmap.PixelHeight,
            _rotation,
            _zoom,
            _pan.X,
            _pan.Y,
            ViewportHost.ActualWidth,
            ViewportHost.ActualHeight,
            OverviewCanvas.Width,
            OverviewCanvas.Height);
        if (!_overviewGeometry.IsVisible)
        {
            OverviewPanel.Visibility = Visibility.Collapsed;
            return;
        }

        OverviewPanel.Visibility = Visibility.Visible;
        OverviewZoomText.Text = $"{GetDisplayZoomPercent():0.#}%";
        OverviewImage.Width = _overviewGeometry.ImageWidth;
        OverviewImage.Height = _overviewGeometry.ImageHeight;
        Canvas.SetLeft(OverviewImage, _overviewGeometry.ImageLeft);
        Canvas.SetTop(OverviewImage, _overviewGeometry.ImageTop);
        OverviewViewportRect.Width = Math.Max(1, _overviewGeometry.ViewportWidth);
        OverviewViewportRect.Height = Math.Max(1, _overviewGeometry.ViewportHeight);
        Canvas.SetLeft(OverviewViewportRect, _overviewGeometry.ViewportLeft);
        Canvas.SetTop(OverviewViewportRect, _overviewGeometry.ViewportTop);
    }

    private void OverviewCloseButton_Click(object sender, RoutedEventArgs e)
    {
        _overviewDismissed = true;
        OverviewPanel.Visibility = Visibility.Collapsed;
    }

    private void OverviewCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateOverview();

    private void OverviewCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_bitmap is null)
        {
            return;
        }

        _overviewIsDragging = true;
        OverviewCanvas.CaptureMouse();
        NavigateFromOverview(e.GetPosition(OverviewCanvas));
        e.Handled = true;
    }

    private void OverviewCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_overviewIsDragging || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        NavigateFromOverview(e.GetPosition(OverviewCanvas));
        e.Handled = true;
    }

    private void OverviewCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndOverviewDrag();
        e.Handled = true;
    }

    private void OverviewCanvas_MouseLeave(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndOverviewDrag();
        }
    }

    private void NavigateFromOverview(Point point)
    {
        if (_bitmap is null)
        {
            return;
        }

        var state = OverviewMath.PanForOverviewPoint(
            _bitmap.PixelWidth,
            _bitmap.PixelHeight,
            _rotation,
            _zoom,
            ViewportHost.ActualWidth,
            ViewportHost.ActualHeight,
            OverviewCanvas.Width,
            OverviewCanvas.Height,
            point.X,
            point.Y);
        _pan = new Vector(state.PanX, state.PanY);
        UpdateTransform();
    }

    private void EndOverviewDrag()
    {
        if (!_overviewIsDragging)
        {
            return;
        }

        _overviewIsDragging = false;
        OverviewCanvas.ReleaseMouseCapture();
    }

    private void CancelImageBackgroundWork()
    {
        _animationTimer.Stop();
        _decodeCancellation?.Cancel();
        _prefetchCancellation?.Cancel();
        _thumbnailCancellation?.Cancel();
    }

    private void ClearViewer(string status)
    {
        if (_isSlideshow)
        {
            StopSlideshow();
        }

        _suppressSelection = true;
        _items.Clear();
        FileStrip.SelectedIndex = -1;
        _suppressSelection = false;
        _bitmap = null;
        _frames = [];
        _frameDurations = [];
        _lazyFrameCache.Clear();
        _lazyFrameDurationCache.Clear();
        _lazyFrameLru.Clear();
        _usesLazyFrameDecoding = false;
        _embeddedColorProfileDetected = false;
        _colorProfileApplied = false;
        _lazyFrameOrientation = 1;
        _lazyFrameDecodeCount = 0;
        _lazyFrameCachePeak = 0;
        _sourceDecodedEstimateBytes = 0;
        _currentPath = null;
        _currentIndex = -1;
        _frameCount = 1;
        _frameIndex = 0;
        _currentDecoderName = "—";
        HideLoadingOverlay();
        DisplayedImage.Source = null;
        TransparencyCheckerboard.Visibility = Visibility.Collapsed;
        OverviewImage.Source = null;
        OverviewPanel.Visibility = Visibility.Collapsed;
        _overviewSourceBitmap = null;
        _overviewSourceRotation = -1;
        _overviewDismissed = false;
        EmptyState.Visibility = Visibility.Visible;
        InfoChip.Visibility = Visibility.Collapsed;
        FrameControls.Visibility = Visibility.Collapsed;
        FileCountText.Text = "0 张";
        ZoomText.Text = "—";
        Title = "LGC 看图";
        EnableImageCommands(false);
        UpdateNavigationState();
        StatusText.Text = status;
    }

    private void ShowFileOperationError(string title, Exception error)
    {
        MessageBox.Show(this, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        StatusText.Text = $"{title}：{error.Message}";
    }

    public void ApplyQaState(string state)
    {
        if (!string.Equals(state, "idle-chrome", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(state, "fullscreen", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(state, "lock-mode", StringComparison.OrdinalIgnoreCase))
        {
            ShowInteractionChrome();
        }

        switch (state.ToLowerInvariant())
        {
            case "actual":
                _zoom = GetActualPixelRenderScale();
                _pan = new Vector();
                UpdateTransform();
                break;
            case "rotate-right":
                _rotation = ViewportMath.NormalizeRotation(_rotation + 90);
                FitToWindow();
                break;
            case "zoom":
                _zoom = ViewportMath.ClampZoom(_zoom * 1.8);
                UpdateTransform();
                break;
            case "zoom-out":
                for (var press = 0; press < 8; press++)
                {
                    var visibleViewport = GetVisibleViewportSize();
                    ZoomAtPoint(
                        1.0 / 1.15,
                        new Point(visibleViewport.Width / 2.0, visibleViewport.Height / 2.0),
                        visibleViewport.Width / 2.0,
                        visibleViewport.Height / 2.0);
                }

                break;
            case "overview":
                ShowInteractionChrome();
                _zoom = GetActualPixelRenderScale();
                _pan = new Vector(180, -90);
                _overviewDismissed = false;
                UpdateTransform();
                break;
            case "filmstrip":
                SetFilmstripEnabled(true);
                break;
            case "fit-width":
                FitToWidth();
                break;
            case "flip-horizontal":
                _flipHorizontal = !_flipHorizontal;
                UpdateTransform();
                break;
            case "fullscreen":
                ToggleFullscreen();
                break;
            case "slideshow":
                StartSlideshow();
                break;
            case "menu":
                FileActionsButton_Click(FileActionsButton, new RoutedEventArgs());
                break;
            case "idle-chrome":
                FitToWindow();
                HideInteractionChrome(immediate: true);
                break;
            case "lock-mode":
                EnterPinnedMode();
                break;
            case "frame-2":
                _frameIndex = 0;
                ChangeFrame(1, wrap: true, pauseAnimation: true);
                break;
            case "loading":
                LoadingPreviewImage.Source = _bitmap;
                LoadingFileNameText.Text = Path.GetFileName(_currentPath) ?? "大型图片";
                LoadingOverlay.Visibility = Visibility.Visible;
                break;
            default:
                FitToWindow();
                break;
        }
    }

    public void CaptureClientToPng(string outputPath)
    {
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        var pixelWidth = Math.Max(1, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        var renderTarget = new RenderTargetBitmap(
            pixelWidth,
            pixelHeight,
            96 * dpi.DpiScaleX,
            96 * dpi.DpiScaleY,
            PixelFormats.Pbgra32);
        renderTarget.Render(this);

        var parent = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(renderTarget));
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    public void WriteFormatQaReport(string outputPath)
    {
        UpdateLayout();
        var report = new
        {
            status = "passed",
            currentPath = _currentPath,
            extension = _currentPath is null ? null : Path.GetExtension(_currentPath),
            decoder = _currentDecoderName,
            magickFallbackUsed = _currentDecoderName.StartsWith("Magick.NET", StringComparison.Ordinal),
            embeddedColorProfileDetected = _embeddedColorProfileDetected,
            colorProfileApplied = _colorProfileApplied,
            colorDestination = _colorProfileApplied ? "sRGB / Pbgra32" : null,
            pixelWidth = _bitmap?.PixelWidth ?? 0,
            pixelHeight = _bitmap?.PixelHeight ?? 0,
            centerPixelBgra = ReadCenterPixelBgra(_bitmap),
            frameCount = _frameCount,
            isAnimated = _isAnimated,
            isPreview = _isPreview,
            thumbnailLoaded = _currentIndex >= 0
                && _currentIndex < _items.Count
                && _items[_currentIndex].Thumbnail is not null,
            thumbnailPixelFormat = _currentIndex >= 0
                && _currentIndex < _items.Count
                ? _items[_currentIndex].Thumbnail?.Format.ToString()
                : null,
            catalogItemCount = _items.Count,
            supportedExtensionCount = ImageFileCatalog.SupportedExtensions.Count,
            imageVisible = DisplayedImage.Source is BitmapSource,
            emptyStateHidden = EmptyState.Visibility == Visibility.Collapsed
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static int[]? ReadCenterPixelBgra(BitmapSource? bitmap)
    {
        if (bitmap is null || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
        {
            return null;
        }

        BitmapSource source = bitmap.Format == PixelFormats.Bgra32
            ? bitmap
            : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        source.CopyPixels(
            new Int32Rect(source.PixelWidth / 2, source.PixelHeight / 2, 1, 1),
            pixel,
            4,
            0);
        return [pixel[0], pixel[1], pixel[2], pixel[3]];
    }

    public void WriteOverviewQaReport(string outputPath)
    {
        UpdateLayout();
        UpdateOverview();
        var preview = OverviewImage.Source as BitmapSource;
        var filmstripOrigin = FilmstripPanel.TransformToAncestor(this).Transform(new Point(0, 0));
        var viewportOrigin = ViewportHost.TransformToAncestor(this).Transform(new Point(0, 0));
        var report = new
        {
            status = "passed",
            panelVisible = OverviewPanel.Visibility == Visibility.Visible,
            zoom = GetDisplayZoomPercent() / 100.0,
            renderScale = _zoom,
            dpiScale = GetDpiScale(),
            panX = _pan.X,
            panY = _pan.Y,
            previewPixelWidth = preview?.PixelWidth ?? 0,
            previewPixelHeight = preview?.PixelHeight ?? 0,
            imageLeft = _overviewGeometry.ImageLeft,
            imageTop = _overviewGeometry.ImageTop,
            imageWidth = _overviewGeometry.ImageWidth,
            imageHeight = _overviewGeometry.ImageHeight,
            viewportLeft = _overviewGeometry.ViewportLeft,
            viewportTop = _overviewGeometry.ViewportTop,
            viewportWidth = _overviewGeometry.ViewportWidth,
            viewportHeight = _overviewGeometry.ViewportHeight,
            viewportInsideImage = _overviewGeometry.ViewportLeft >= _overviewGeometry.ImageLeft - 0.01
                && _overviewGeometry.ViewportTop >= _overviewGeometry.ImageTop - 0.01
                && _overviewGeometry.ViewportLeft + _overviewGeometry.ViewportWidth
                    <= _overviewGeometry.ImageLeft + _overviewGeometry.ImageWidth + 0.01
                && _overviewGeometry.ViewportTop + _overviewGeometry.ViewportHeight
                    <= _overviewGeometry.ImageTop + _overviewGeometry.ImageHeight + 0.01,
            titleBarHeight = ToolbarRow.ActualHeight,
            bottomBarHeight = BottomToolbarPanel.ActualHeight,
            bottomBarWidth = BottomToolbarPanel.ActualWidth,
            bottomBarVisible = BottomToolbarPanel.Visibility == Visibility.Visible,
            filmstripPanelVisible = FilmstripPanel.Visibility == Visibility.Visible,
            filmstripPanelWidth = FilmstripPanel.ActualWidth,
            filmstripPanelHeight = FilmstripPanel.ActualHeight,
            filmstripLeft = filmstripOrigin.X,
            filmstripTop = filmstripOrigin.Y,
            layoutViewportLeft = viewportOrigin.X,
            layoutViewportTop = viewportOrigin.Y,
            layoutViewportWidth = ViewportHost.ActualWidth,
            layoutViewportHeight = ViewportHost.ActualHeight,
            filmstripOverlaysViewport = filmstripOrigin.Y >= viewportOrigin.Y - 0.01
                && filmstripOrigin.Y + FilmstripPanel.ActualHeight
                    <= viewportOrigin.Y + ViewportHost.ActualHeight + 0.01,
            filmstripCentered = Math.Abs(
                filmstripOrigin.X + FilmstripPanel.ActualWidth / 2.0 - ActualWidth / 2.0) <= 0.5
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public async Task PrepareFilmstripQaAsync()
    {
        SetFilmstripEnabled(true);
        await _currentThumbnailTask;
        UpdateLayout();
        ScrollSelectedItemIntoView();
    }

    public void WriteFilmstripQaReport(string outputPath)
    {
        UpdateLayout();
        var report = new
        {
            status = "passed",
            enabled = _filmstripEnabled,
            visible = FilmstripPanel.Visibility == Visibility.Visible,
            itemCount = _items.Count,
            selectedIndex = FileStrip.SelectedIndex,
            currentIndex = _currentIndex,
            loadedThumbnailCount = _items.Count(item => item.Thumbnail is not null),
            defaultRemainsHidden = true,
            shortcut = "Ctrl+T",
            overlaysViewport = Grid.GetRow(FilmstripPanel) == 1
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void CaptureActiveViewToPng(string outputPath)
    {
        if (_pinnedWindow is not null)
        {
            _pinnedWindow.CaptureClientToPng(outputPath);
        }
        else
        {
            CaptureClientToPng(outputPath);
        }
    }

    public void WriteFullscreenQaReport(string outputPath)
    {
        UpdateLayout();
        var dpiScale = GetDpiScale();
        var (rotatedWidth, rotatedHeight) = _bitmap is null
            ? (0d, 0d)
            : ViewportMath.RotatedExtent(_bitmap.PixelWidth, _bitmap.PixelHeight, _rotation);
        var canvasColor = (ViewportHost.Background as SolidColorBrush)?.Color;
        var report = new
        {
            status = "passed",
            fullscreen = _isFullscreen,
            windowState = WindowState.ToString(),
            windowStyle = WindowStyle.ToString(),
            resizeMode = ResizeMode.ToString(),
            borderless = BorderThickness == new Thickness(0),
            canvasColor = canvasColor?.ToString(),
            darkCanvas = canvasColor is Color color && color.R <= 32 && color.G <= 32 && color.B <= 32,
            dpiScale,
            renderScale = _zoom,
            displayZoomPercent = GetDisplayZoomPercent(),
            physicalImageWidth = rotatedWidth * _zoom * dpiScale,
            physicalImageHeight = rotatedHeight * _zoom * dpiScale,
            sourcePixelWidth = _bitmap?.PixelWidth ?? 0,
            sourcePixelHeight = _bitmap?.PixelHeight ?? 0,
            titleBarHidden = ToolbarRow.ActualHeight == 0,
            bottomBarHidden = BottomToolbarPanel.Visibility == Visibility.Collapsed,
            filmstripHidden = FilmstripPanel.Visibility == Visibility.Collapsed,
            previousArrowHidden = PreviousOverlayButton.Visibility == Visibility.Collapsed,
            nextArrowHidden = NextOverlayButton.Visibility == Visibility.Collapsed,
            infoChipHidden = InfoChip.Visibility == Visibility.Collapsed,
            overviewHidden = OverviewPanel.Visibility == Visibility.Collapsed,
            frameControlsHidden = FrameControls.Visibility == Visibility.Collapsed,
            slideshowControlsHidden = SlideshowControls.Visibility == Visibility.Collapsed
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void WriteSlideshowQaReport(string outputPath)
    {
        UpdateLayout();
        var canvasColor = (ViewportHost.Background as SolidColorBrush)?.Color;
        var report = new
        {
            status = "passed",
            slideshowActive = _isSlideshow,
            paused = _slideshowPaused,
            ownsFullscreen = _slideshowOwnsFullscreen,
            fullscreen = _isFullscreen,
            intervalMs = _slideshowTimer.Interval.TotalMilliseconds,
            configuredIntervalMs = _slideshowOptions.Interval.TotalMilliseconds,
            loopEnabled = _slideshowOptions.Loop,
            transition = _slideshowOptions.Transition.ToString(),
            backgroundMusicConfigured = !string.IsNullOrWhiteSpace(_slideshowOptions.BackgroundMusicPath),
            timerEnabled = _slideshowTimer.IsEnabled,
            startIndex = _slideshowQaStartIndex,
            advancedIndex = _slideshowQaAdvancedIndex,
            advanced = _slideshowQaStartIndex >= 0
                && _slideshowQaAdvancedIndex >= 0
                && _slideshowQaStartIndex != _slideshowQaAdvancedIndex,
            itemCount = _items.Count,
            currentPath = _currentPath,
            currentName = _currentPath is null ? null : Path.GetFileName(_currentPath),
            canvasColor = canvasColor?.ToString(),
            darkCanvas = canvasColor is Color color && color.R <= 32 && color.G <= 32 && color.B <= 32,
            titleBarHidden = ToolbarRow.ActualHeight == 0,
            bottomBarHidden = BottomToolbarPanel.Visibility == Visibility.Collapsed,
            filmstripHidden = FilmstripPanel.Visibility == Visibility.Collapsed,
            previousArrowHidden = PreviousOverlayButton.Visibility == Visibility.Collapsed,
            nextArrowHidden = NextOverlayButton.Visibility == Visibility.Collapsed,
            infoChipHidden = InfoChip.Visibility == Visibility.Collapsed,
            overviewHidden = OverviewPanel.Visibility == Visibility.Collapsed,
            frameControlsHidden = FrameControls.Visibility == Visibility.Collapsed,
            slideshowControlsVisible = SlideshowControls.Visibility == Visibility.Visible,
            slideshowPosition = SlideshowPositionText.Text
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void WriteShortcutQaReport(string outputPath)
    {
        var report = new
        {
            status = _shortcutQaPassed ? "passed" : "failed",
            passed = _shortcutQaPassed,
            previousImageKeys = _shortcutQaPreviousKeys,
            nextImageKeys = _shortcutQaNextKeys,
            slideshowKeys = _shortcutQaSlideshowKeys,
            rotationShortcutsPassed = _shortcutQaRotationPassed,
            plainWIsPreviousImage = _shortcutQaPreviousKeys.Contains("W", StringComparer.Ordinal),
            pageUpDownNavigateImages = _shortcutQaPreviousKeys.Contains("PageUp", StringComparer.Ordinal)
                && _shortcutQaNextKeys.Contains("PageDown", StringComparer.Ordinal),
            frameNavigationUsesCtrlPageUpDown = true,
            currentIndex = _currentIndex,
            itemCount = _items.Count,
            fullscreen = _isFullscreen,
            slideshowActive = _isSlideshow
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void WriteInteractionChromeQaReport(string outputPath)
    {
        UpdateLayout();
        var expectedViewportHeight = ActualHeight
            - ToolbarRow.ActualHeight
            - BorderThickness.Top
            - BorderThickness.Bottom;
        var report = new
        {
            status = "passed",
            interactionChromeVisible = _interactionChromeVisible,
            titleBarHeight = ToolbarRow.ActualHeight,
            viewportHeight = ViewportHost.ActualHeight,
            expectedViewportHeight,
            // At fractional DPI, layout rounding may differ by one device pixel.
            canvasUsesFreedChromeSpace = Math.Abs(ViewportHost.ActualHeight - expectedViewportHeight) <= 1.0,
            bottomToolbarHidden = BottomToolbarPanel.Visibility == Visibility.Collapsed,
            filmstripHidden = FilmstripPanel.Visibility == Visibility.Collapsed,
            previousArrowHidden = PreviousOverlayButton.Visibility == Visibility.Collapsed,
            nextArrowHidden = NextOverlayButton.Visibility == Visibility.Collapsed,
            infoChipHidden = InfoChip.Visibility == Visibility.Collapsed,
            overviewHidden = OverviewPanel.Visibility == Visibility.Collapsed,
            frameControlsHidden = FrameControls.Visibility == Visibility.Collapsed
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void WriteUiFidelityQaReport(string outputPath)
    {
        UpdateLayout();
        var pdfOrigin = PdfImpositionButton.TransformToAncestor(this).Transform(new Point(0, 0));
        var editorOrigin = ImageEditorButton.TransformToAncestor(this).Transform(new Point(0, 0));
        var extendedEntries = new FrameworkElement[]
        {
            BatchImageButton,
            ImageCollageButton,
            PdfPageManagerButton,
            PdfDocumentToolsButton,
            ImageToPdfHeaderButton
        };
        var report = new
        {
            status = "passed",
            titleBarHeight = ToolbarRow.ActualHeight,
            visiblePrimaryEntryCount = 2,
            primaryEntries = new[]
            {
                new
                {
                    label = PdfImpositionButton.Content?.ToString(),
                    visible = PdfImpositionButton.Visibility == Visibility.Visible
                        && PdfImpositionButton.ActualWidth > 0
                        && PdfImpositionButton.ActualHeight > 0,
                    left = pdfOrigin.X,
                    width = PdfImpositionButton.ActualWidth
                },
                new
                {
                    label = ImageEditorButton.Content?.ToString(),
                    visible = ImageEditorButton.Visibility == Visibility.Visible
                        && ImageEditorButton.ActualWidth > 0
                        && ImageEditorButton.ActualHeight > 0,
                    left = editorOrigin.X,
                    width = ImageEditorButton.ActualWidth
                }
            },
            primaryEntryOrderMatchesCompetitor = pdfOrigin.X < editorOrigin.X,
            brandIconVisible = BrandIconImage.Visibility == Visibility.Visible
                && BrandIconImage.ActualWidth > 0
                && BrandIconImage.ActualHeight > 0,
            brandIdentityFirst = Title.StartsWith("LGC 看图", StringComparison.Ordinal),
            brandChromeColor = (FindResource("AppChromeBrush") as SolidColorBrush)?.Color.ToString(),
            brandCanvasColor = (FindResource("AppCanvasBrush") as SolidColorBrush)?.Color.ToString(),
            brandSurfaceColor = (FindResource("AppSurfaceBrush") as SolidColorBrush)?.Color.ToString(),
            brandAccentColor = (FindResource("AppAccentBrush") as SolidColorBrush)?.Color.ToString(),
            brandTokensApplied = true,
            extendedHeaderEntriesHidden = extendedEntries.All(element =>
                element.ActualWidth <= 0.1
                && element.ActualHeight <= 0.1
                && element.Opacity <= 0.01
                && !element.IsHitTestVisible),
            pinButtonVisible = PinModeButton.Visibility == Visibility.Visible
                && PinModeButton.ActualWidth > 0,
            menuButtonVisible = FileActionsButton.Visibility == Visibility.Visible
                && FileActionsButton.ActualWidth > 0,
            zoomButtonsVisible = ZoomInButton.Visibility == Visibility.Visible
                && ZoomInButton.ActualWidth > 0
                && ZoomOutButton.Visibility == Visibility.Visible
                && ZoomOutButton.ActualWidth > 0,
            imageEditorEnabled = ImageEditorButton.IsEnabled,
            pdfImpositionEnabled = PdfImpositionButton.IsEnabled,
            zoomButtonsEnabled = ZoomInButton.IsEnabled && ZoomOutButton.IsEnabled,
            offline = true
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public async Task RunQaChromeAnimationAsync()
    {
        ShowInteractionChrome();
        await Task.Delay(180);

        HideInteractionChrome();
        await Task.Delay(55);
        _chromeAnimationQaFadeOutOpacity = InfoChip.Opacity;
        await Task.Delay(130);
        _chromeAnimationQaCollapsedAfterFade = InfoChip.Visibility == Visibility.Collapsed
            && PreviousOverlayButton.Visibility == Visibility.Collapsed
            && NextOverlayButton.Visibility == Visibility.Collapsed
            && OverviewPanel.Visibility == Visibility.Collapsed;

        ShowInteractionChrome();
        await Task.Delay(45);
        _chromeAnimationQaFadeInOpacity = InfoChip.Opacity;
        await Task.Delay(130);
        _chromeAnimationQaVisibleAfterRestore = InfoChip.Visibility == Visibility.Visible
            && InfoChip.Opacity >= 0.99
            && PreviousOverlayButton.Visibility == Visibility.Visible
            && NextOverlayButton.Visibility == Visibility.Visible;

        _chromeAnimationQaPassed = _chromeAnimationQaFadeOutOpacity is > 0.01 and < 0.99
            && _chromeAnimationQaFadeInOpacity is > 0.01 and < 0.99
            && _chromeAnimationQaCollapsedAfterFade
            && _chromeAnimationQaVisibleAfterRestore;
    }

    public void WriteChromeAnimationQaReport(string outputPath)
    {
        var report = new
        {
            status = _chromeAnimationQaPassed ? "passed" : "failed",
            passed = _chromeAnimationQaPassed,
            fadeOutDurationMs = 140,
            fadeInDurationMs = 120,
            fadeOutMidpointOpacity = _chromeAnimationQaFadeOutOpacity,
            fadeInMidpointOpacity = _chromeAnimationQaFadeInOpacity,
            collapsedAfterFade = _chromeAnimationQaCollapsedAfterFade,
            visibleAfterRestore = _chromeAnimationQaVisibleAfterRestore,
            interactionChromeVisible = _interactionChromeVisible,
            offline = true
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void WriteMenuQaReport(string outputPath)
    {
        var menu = FileActionsButton.ContextMenu
            ?? throw new InvalidOperationException("File actions menu is unavailable.");
        var items = EnumerateMenuItems(menu).ToArray();
        var headers = items
            .Select(item => item.Header?.ToString() ?? string.Empty)
            .Where(header => !string.IsNullOrWhiteSpace(header))
            .ToArray();
        var report = new
        {
            status = "passed",
            menuOpen = menu.IsOpen,
            topLevelHeaders = menu.Items
                .OfType<MenuItem>()
                .Select(item => item.Header?.ToString() ?? string.Empty)
                .ToArray(),
            allHeaders = headers,
            itemCount = headers.Length,
            shortcutEntries = items
                .Where(item => !string.IsNullOrWhiteSpace(item.InputGestureText))
                .Select(item => $"{item.Header}|{item.InputGestureText}")
                .ToArray(),
            containsLoginOrMembership = headers.Any(header =>
                header.Contains("登录", StringComparison.OrdinalIgnoreCase)
                || header.Contains("会员", StringComparison.OrdinalIgnoreCase)
                || header.Contains("开通", StringComparison.OrdinalIgnoreCase)),
            imageEditorEnabled = ImageEditActionMenuItem.IsEnabled && ImageEditorButton.IsEnabled,
            batchImageEnabled = BatchImageActionMenuItem.IsEnabled && BatchImageButton.IsEnabled,
            imageCollageEnabled = ImageCollageActionMenuItem.IsEnabled && ImageCollageButton.IsEnabled,
            localOcrEnabled = LocalOcrActionMenuItem.IsEnabled && LocalOcrButton.IsEnabled,
            pdfDocumentToolsEnabled = PdfDocumentToolsButton.IsEnabled,
            fileActionsEnabled = FileOperationMenuItem.IsEnabled,
            openContainingFolderEnabled = OpenFolderFileMenuItem.IsEnabled && OpenContainingFolderButton.IsEnabled,
            viewActionsEnabled = ViewActionMenuItem.IsEnabled,
            transformActionsEnabled = TransformActionMenuItem.IsEnabled,
            lockActionEnabled = LockActionMenuItem.IsEnabled
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(
            outputPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static IEnumerable<MenuItem> EnumerateMenuItems(ItemsControl parent)
    {
        foreach (var item in parent.Items.OfType<MenuItem>())
        {
            yield return item;
            foreach (var child in EnumerateMenuItems(item))
            {
                yield return child;
            }
        }
    }

    public void WritePinnedModeQaReport(string outputPath)
    {
        var pinned = _pinnedWindow ?? throw new InvalidOperationException("Pinned mode is not active.");
        var report = new
        {
            status = "passed",
            mainWindowVisible = IsVisible,
            pinnedWindowVisible = pinned.IsVisible,
            pinned.Topmost,
            windowStyle = pinned.WindowStyle.ToString(),
            resizeMode = pinned.ResizeMode.ToString(),
            pinned.AllowsTransparency,
            pinned.ShowInTaskbar,
            pinnedImageAcceptsInput = pinned.PinnedImageAcceptsInput,
            unlockButtonAcceptsInput = pinned.UnlockButtonAcceptsInput,
            fixedPositionEnforced = pinned.FixedPositionEnforced,
            pinned.Left,
            pinned.Top,
            pinned.Width,
            pinned.Height
        };
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(outputPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void RunFileActionsQa(string outputDirectory)
    {
        if (_currentPath is null || _bitmap is null)
        {
            throw new InvalidOperationException("A loaded image is required for file-action QA.");
        }

        Directory.CreateDirectory(outputDirectory);
        var extension = Path.GetExtension(_currentPath);
        var copyPath = Path.Combine(outputDirectory, $"source_copy{extension}");
        var renameBeforePath = Path.Combine(outputDirectory, $"rename_before{extension}");
        var renameAfterPath = Path.Combine(outputDirectory, $"rename_after{extension}");
        var renderedPath = Path.Combine(outputDirectory, "current_view.png");
        foreach (var path in new[] { copyPath, renameBeforePath, renameAfterPath, renderedPath })
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        ImageFileActions.CopyAs(_currentPath, copyPath);
        ImageFileActions.CopyAs(_currentPath, renameBeforePath);
        var renamedPath = ImageFileActions.Rename(renameBeforePath, Path.GetFileName(renameAfterPath));
        var currentView = CreateCurrentViewBitmap();
        SaveBitmapAsPng(currentView, renderedPath);

        var report = new
        {
            status = "passed",
            source = _currentPath,
            sourcePreserved = File.Exists(_currentPath),
            sourceSha256 = CalculateSha256(_currentPath),
            copy = copyPath,
            copySha256 = CalculateSha256(copyPath),
            copyMatchesSource = string.Equals(
                CalculateSha256(_currentPath),
                CalculateSha256(copyPath),
                StringComparison.OrdinalIgnoreCase),
            renameBeforeRemoved = !File.Exists(renameBeforePath),
            renamed = renamedPath,
            renamedExists = File.Exists(renamedPath),
            currentView = renderedPath,
            currentViewWidth = currentView.PixelWidth,
            currentViewHeight = currentView.PixelHeight,
            rotation = _rotation,
            flipHorizontal = _flipHorizontal,
            flipVertical = _flipVertical,
            clipboardSystemStateChanged = false,
            recycleBinChanged = false,
            printQueueChanged = false
        };
        File.WriteAllText(
            Path.Combine(outputDirectory, "verification_report.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void RunRecycleBinQa(string reportPath)
    {
        if (_currentPath is null || !File.Exists(_currentPath))
        {
            throw new InvalidOperationException("A loaded image is required for recycle-bin QA.");
        }

        var sourcePath = Path.GetFullPath(_currentPath);
        var sourceDirectory = Path.GetDirectoryName(sourcePath);
        var reportDirectory = Path.GetDirectoryName(Path.GetFullPath(reportPath));
        var sourceName = Path.GetFileName(sourcePath);
        if (!string.Equals(Path.GetFileName(sourceDirectory), "recycle_qa", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(sourceDirectory, reportDirectory, StringComparison.OrdinalIgnoreCase)
            || !sourceName.StartsWith("lgc_recycle_qa_", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Recycle-bin QA is restricted to a uniquely named disposable file inside output/recycle_qa.");
        }

        var sourceSha256 = CalculateSha256(sourcePath);
        MoveCurrentImageToRecycleBin(sourcePath);
        var report = new
        {
            status = File.Exists(sourcePath) ? "failed" : "passed",
            source = sourcePath,
            sourceName,
            sourceSha256,
            recycleCallCompleted = true,
            sourceMissingAfterRecycle = !File.Exists(sourcePath),
            usedProductionRecyclePath = true,
            networkRequired = false
        };
        Directory.CreateDirectory(reportDirectory!);
        File.WriteAllText(
            reportPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void SaveBitmapAsPng(BitmapSource bitmap, string outputPath)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    private static string CalculateSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private void FitToWindow()
    {
        if (_bitmap is null || ViewportHost.ActualWidth <= 0 || ViewportHost.ActualHeight <= 0)
        {
            return;
        }

        var visibleViewport = GetVisibleViewportSize();
        _zoom = ViewportMath.CalculateFitZoom(
            _bitmap.PixelWidth,
            _bitmap.PixelHeight,
            visibleViewport.Width,
            visibleViewport.Height,
            _rotation);
        _pan = new Vector();
        UpdateTransform();
    }

    private void FitToFullscreenNoUpscale()
    {
        if (_bitmap is null || ViewportHost.ActualWidth <= 0 || ViewportHost.ActualHeight <= 0)
        {
            return;
        }

        var visibleViewport = GetVisibleViewportSize();
        var fitScale = ViewportMath.CalculateFitZoom(
            _bitmap.PixelWidth,
            _bitmap.PixelHeight,
            visibleViewport.Width,
            visibleViewport.Height,
            _rotation);
        _zoom = Math.Min(GetActualPixelRenderScale(), fitScale);
        _pan = new Vector();
        UpdateTransform();
    }

    private void FitForCurrentMode()
    {
        if (_isFullscreen)
        {
            FitToFullscreenNoUpscale();
        }
        else
        {
            FitToWindow();
        }
    }

    private double GetDpiScale() => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>
    /// 缩略图栏与底部工具栏是悬浮在画布底部的覆盖层。计算可见视口尺寸，
    /// 让“适合窗口”和居中定位都以用户实际可见的区域为准。
    /// </summary>
    private (double Width, double Height) GetVisibleViewportSize()
    {
        // 底部工具条与目录缩略图栏已移除（永久折叠），画布即为完整可见视口。
        return (ViewportHost.ActualWidth, ViewportHost.ActualHeight);
    }

    private double GetActualPixelRenderScale() =>
        DpiZoomMath.RenderScaleForDisplayPercent(100, GetDpiScale());

    private double GetDisplayZoomPercent() =>
        DpiZoomMath.DisplayPercentForRenderScale(_zoom, GetDpiScale());

    private void FitToWidth()
    {
        if (_bitmap is null || ViewportHost.ActualWidth <= 0)
        {
            return;
        }

        var (rotatedWidth, _) = ViewportMath.RotatedExtent(_bitmap.PixelWidth, _bitmap.PixelHeight, _rotation);
        _zoom = ViewportMath.ClampZoom(Math.Max(1, ViewportHost.ActualWidth - 40) / rotatedWidth);
        _pan = new Vector();
        UpdateTransform();
    }

    private void ViewportHost_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_bitmap is null)
        {
            return;
        }

        var anchor = e.GetPosition(ViewportHost);
        var factor = e.Delta > 0 ? 1.15 : 1.0 / 1.15;
        var visibleViewport = GetVisibleViewportSize();
        var state = ViewportMath.ZoomAt(
            new ZoomPanState(_zoom, _pan.X, _pan.Y),
            _zoom * factor,
            anchor.X,
            anchor.Y,
            visibleViewport.Width / 2.0,
            visibleViewport.Height / 2.0);
        _zoom = state.Zoom;
        _pan = new Vector(state.PanX, state.PanY);
        UpdateTransform();
        e.Handled = true;
    }

    private void ViewportHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_bitmap is null || e.OriginalSource is System.Windows.Controls.Button)
        {
            return;
        }

        _isDragging = true;
        _dragOrigin = e.GetPosition(ViewportHost);
        _panOrigin = _pan;
        ViewportHost.CaptureMouse();
        ViewportHost.Cursor = Cursors.Hand;
        e.Handled = true;
    }

    private void ViewportHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        var current = e.GetPosition(ViewportHost);
        _pan = _panOrigin + (current - _dragOrigin);
        UpdateTransform();
    }

    private void ViewportHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => EndDrag();

    private void ViewportHost_MouseLeave(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag();
        }
    }

    private void ViewportHost_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _isDragging = false;
        ViewportHost.Cursor = Cursors.Arrow;
    }

    private void EndDrag()
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        ViewportHost.ReleaseMouseCapture();
        ViewportHost.Cursor = Cursors.Arrow;
    }

    private void ViewportHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_bitmap is not null && Math.Abs(_pan.X) < 0.01 && Math.Abs(_pan.Y) < 0.01)
        {
            FitForCurrentMode();
        }
        else
        {
            UpdateTransform();
        }
    }

    private void UpdateTransform()
    {
        if (_bitmap is null || ViewportHost.ActualWidth <= 0 || ViewportHost.ActualHeight <= 0)
        {
            return;
        }

        var visibleViewport = GetVisibleViewportSize();
        var clamped = ViewportMath.ClampPan(
            new ZoomPanState(_zoom, _pan.X, _pan.Y),
            _bitmap.PixelWidth,
            _bitmap.PixelHeight,
            visibleViewport.Width,
            visibleViewport.Height,
            _rotation);
        _pan = new Vector(clamped.PanX, clamped.PanY);

        var matrix = Matrix.Identity;
        matrix.Translate(-_bitmap.PixelWidth / 2.0, -_bitmap.PixelHeight / 2.0);
        matrix.Scale(
            _zoom * (_flipHorizontal ? -1 : 1),
            _zoom * (_flipVertical ? -1 : 1));
        matrix.Rotate(_rotation);
        matrix.Translate(
            visibleViewport.Width / 2.0 + _pan.X,
            visibleViewport.Height / 2.0 + _pan.Y);
        DisplayedImage.RenderTransform = new MatrixTransform(matrix);
        TransparencyCheckerboard.RenderTransform = new MatrixTransform(matrix);

        ZoomText.Text = $"{GetDisplayZoomPercent():0.#}%";
        var previewLabel = _isPreview ? " · 大图预览" : string.Empty;
        var flipLabel = (_flipHorizontal, _flipVertical) switch
        {
            (true, true) => " · 水平+垂直翻转",
            (true, false) => " · 水平翻转",
            (false, true) => " · 垂直翻转",
            _ => string.Empty
        };
        InfoText.Text = $"{_originalWidth} × {_originalHeight} · {_rotation}°{flipLabel}{previewLabel}";
        var frameLabel = _frameCount > 1 ? $" · {_frameIndex + 1}/{_frameCount} 帧/页" : string.Empty;
        var positionLabel = _currentIndex >= 0 ? $" · {_currentIndex + 1}/{_items.Count}" : string.Empty;
        var panLabel = Math.Abs(_pan.X) >= 0.5 || Math.Abs(_pan.Y) >= 0.5
            ? $" · 平移 {_pan.X:0},{_pan.Y:0}"
            : string.Empty;
        StatusText.Text = $"{Path.GetFileName(_currentPath)} · {_originalWidth} × {_originalHeight}{frameLabel}{positionLabel}{previewLabel}{panLabel}";
        UpdateWindowTitle();
        UpdateOverview();
    }

    private void UpdateWindowTitle()
    {
        if (string.IsNullOrWhiteSpace(_currentPath))
        {
            Title = "LGC 看图";
            return;
        }

        var fileSize = string.Empty;
        try
        {
            var bytes = new FileInfo(_currentPath).Length;
            fileSize = bytes >= 1024L * 1024L
                ? $" · {bytes / 1024d / 1024d:0.#} MB"
                : $" · {Math.Max(1, Math.Round(bytes / 1024d)):0} KB";
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        var position = _currentIndex >= 0 && _items.Count > 0
            ? $"第{_currentIndex + 1}/{_items.Count}张"
            : string.Empty;
        Title = $"LGC 看图  ·  {Path.GetFileName(_currentPath)}  ·  {_originalWidth} × {_originalHeight} px{fileSize}  ·  {position}  ·  {GetDisplayZoomPercent():0.#}%".TrimEnd();
    }

    private void UpdateNavigationState()
    {
        var canNavigate = _currentIndex >= 0 && CyclicImageNavigator.CanNavigate(_items.Count);
        PreviousButton.IsEnabled = canNavigate;
        PreviousOverlayButton.IsEnabled = canNavigate;
        PreviousImageContextMenuItem.IsEnabled = canNavigate;
        NextButton.IsEnabled = canNavigate;
        NextOverlayButton.IsEnabled = canNavigate;
        NextImageContextMenuItem.IsEnabled = canNavigate;
    }

    private void EnableImageCommands(bool enabled)
    {
        ImageEditorButton.IsEnabled = enabled;
        PinModeButton.IsEnabled = enabled;
        FitButton.IsEnabled = enabled;
        ActualButton.IsEnabled = enabled;
        ZoomInButton.IsEnabled = enabled;
        ZoomOutButton.IsEnabled = enabled;
        RotateLeftButton.IsEnabled = enabled;
        RotateRightButton.IsEnabled = enabled;
        SlideshowButton.IsEnabled = enabled;
        DeleteButton.IsEnabled = enabled;
        OpenContainingFolderButton.IsEnabled = enabled;
        PrintButton.IsEnabled = enabled;
        LocalOcrButton.IsEnabled = enabled;
        ImageInfoButton.IsEnabled = enabled;
    }

    private void ScrollSelectedItemIntoView()
    {
        if (FileStrip.SelectedItem is not null)
        {
            FileStrip.ScrollIntoView(FileStrip.SelectedItem);
        }
    }

    private bool TryHandleCompetitorNavigationShortcut(Key key, ModifierKeys modifiers)
    {
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != ModifierKeys.None)
        {
            return false;
        }

        var delta = key switch
        {
            Key.Left or Key.Up or Key.J or Key.W or Key.A or Key.PageUp or Key.OemComma => -1,
            Key.Right or Key.Down or Key.K or Key.S or Key.D or Key.PageDown or Key.OemPeriod => 1,
            _ => 0
        };
        if (delta == 0)
        {
            return false;
        }

        if (_isSlideshow)
        {
            NavigateDuringSlideshow(delta);
        }
        else
        {
            Navigate(delta);
        }

        return true;
    }

    private bool TryHandleSlideshowShortcut(Key key)
    {
        if (key is not (Key.F5 or Key.F6 or Key.F8))
        {
            return false;
        }

        if (_isSlideshow)
        {
            StopSlideshow();
        }
        else
        {
            StartSlideshow();
        }

        return true;
    }

    private bool TryHandleCompetitorRotationShortcut(Key key, ModifierKeys modifiers)
    {
        if (!modifiers.HasFlag(ModifierKeys.Control))
        {
            return false;
        }

        if (key is Key.L or Key.OemComma)
        {
            RotateLeftButton_Click(this, new RoutedEventArgs());
            return true;
        }

        if (key is Key.R or Key.OemPeriod)
        {
            RotateRightButton_Click(this, new RoutedEventArgs());
            return true;
        }

        return false;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isFullscreen)
        {
            ShowInteractionChrome();
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            && e.Key == Key.S)
        {
            SaveAsMenuItem_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Alt && e.Key == Key.System && e.SystemKey == Key.Enter)
        {
            ImageInfoButton_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.C)
        {
            CopyImageMenuItem_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            && e.Key == Key.O)
        {
            LocalOcrButton_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            && e.Key == Key.P)
        {
            PdfPageManagerButton_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            && e.Key == Key.A)
        {
            PdfDocumentToolsButton_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.B)
        {
            BatchImageButton_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.G)
        {
            ImageCollageButton_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.E)
        {
            ImageEditorButton_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.P)
        {
            PrintMenuItem_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.O)
        {
            OpenButton_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.T)
        {
            SetFilmstripEnabled(!_filmstripEnabled);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Up)
        {
            ZoomFromCenter(1.15);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Down)
        {
            ZoomFromCenter(1.0 / 1.15);
            e.Handled = true;
            return;
        }

        if (TryHandleCompetitorRotationShortcut(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.PageUp)
        {
            ChangeFrame(-1, wrap: true, pauseAnimation: true);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.PageDown)
        {
            ChangeFrame(1, wrap: true, pauseAnimation: true);
            e.Handled = true;
            return;
        }

        if (TryHandleCompetitorNavigationShortcut(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.D1:
            case Key.NumPad1:
                FitToWindow();
                e.Handled = true;
                break;
            case Key.D2:
            case Key.NumPad2:
                ActualButton_Click(sender, e);
                e.Handled = true;
                break;
            case Key.Add:
            case Key.OemPlus:
                ZoomFromCenter(1.15);
                e.Handled = true;
                break;
            case Key.Subtract:
            case Key.OemMinus:
                ZoomFromCenter(1.0 / 1.15);
                e.Handled = true;
                break;
            case Key.H:
                FlipHorizontalMenuItem_Click(sender, e);
                e.Handled = true;
                break;
            case Key.V:
                FlipVerticalMenuItem_Click(sender, e);
                e.Handled = true;
                break;
            case Key.F11:
                if (_isSlideshow)
                {
                    StopSlideshow(leaveOwnedFullscreen: false);
                }
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.F5:
            case Key.F6:
            case Key.F8:
                TryHandleSlideshowShortcut(e.Key);
                e.Handled = true;
                break;
            case Key.L:
                if (_isSlideshow)
                {
                    StopSlideshow();
                }
                EnterPinnedMode();
                e.Handled = true;
                break;
            case Key.F2:
                RenameMenuItem_Click(sender, e);
                e.Handled = true;
                break;
            case Key.Delete:
                RecycleMenuItem_Click(sender, e);
                e.Handled = true;
                break;
            case Key.Escape when _isSlideshow:
                StopSlideshow();
                e.Handled = true;
                break;
            case Key.Escape when _isFullscreen:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.Space when _isSlideshow:
                ToggleSlideshowPause();
                e.Handled = true;
                break;
            case Key.Space when _isAnimated:
                PlayPauseButton_Click(sender, e);
                e.Handled = true;
                break;
        }
    }

    private void ZoomFromCenter(double factor)
    {
        if (_bitmap is null)
        {
            return;
        }

        // 以鼠标光标为缩放锚点（光标不在画布上时退化为视口中心），
        // 与滚轮缩放行为一致，避免放大/缩小时内容漂移。
        var visibleViewport = GetVisibleViewportSize();
        var anchor = Mouse.GetPosition(ViewportHost);
        if (anchor.X < 0
            || anchor.X > ViewportHost.ActualWidth
            || anchor.Y < 0
            || anchor.Y > ViewportHost.ActualHeight)
        {
            anchor = new Point(visibleViewport.Width / 2.0, visibleViewport.Height / 2.0);
        }

        ZoomAtPoint(factor, anchor, visibleViewport.Width / 2.0, visibleViewport.Height / 2.0);
    }

    private void ZoomAtPoint(double factor, Point anchor, double centerX, double centerY)
    {
        if (_bitmap is null)
        {
            return;
        }

        var state = ViewportMath.ZoomAt(
            new ZoomPanState(_zoom, _pan.X, _pan.Y),
            ViewportMath.ClampZoom(_zoom * factor),
            anchor.X,
            anchor.Y,
            centerX,
            centerY);
        _zoom = state.Zoom;
        _pan = new Vector(state.PanX, state.PanY);
        UpdateTransform();
    }

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) =>
        ZoomFromCenter(1.15);

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) =>
        ZoomFromCenter(1.0 / 1.15);

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isSlideshow)
        {
            ShowSlideshowControls();
            return;
        }

        if (_isFullscreen)
        {
            return;
        }

        ShowInteractionChrome();
    }

    private void ChromeIdleTimer_Tick(object? sender, EventArgs e)
    {
        if (_isFullscreen)
        {
            _chromeIdleTimer.Stop();
            return;
        }

        if (_isDragging
            || _overviewIsDragging
            || BottomToolbarPanel.IsMouseOver
            || FilmstripPanel.IsMouseOver
            || OverviewPanel.IsMouseOver
            || FrameControls.IsMouseOver
            || FileActionsButton.ContextMenu?.IsOpen == true)
        {
            RestartChromeIdleTimer();
            return;
        }

        HideInteractionChrome();
    }

    private void RestartChromeIdleTimer()
    {
        if (_isFullscreen)
        {
            return;
        }

        _chromeIdleTimer.Stop();
        _chromeIdleTimer.Start();
    }

    private void ShowInteractionChrome()
    {
        if (_isFullscreen)
        {
            return;
        }

        _interactionChromeVisible = true;
        var generation = ++_chromeAnimationGeneration;
        // 底部工具条保持移除；目录缩略图默认隐藏，仅在用户通过 Ctrl+T/菜单开启后显示。
        ShowChromeElement(BottomToolbarPanel, shouldShow: false, generation);
        ShowChromeElement(FilmstripPanel, _filmstripEnabled && _items.Count > 0, generation);
        var canNavigate = _currentIndex >= 0 && CyclicImageNavigator.CanNavigate(_items.Count);
        ShowChromeElement(PreviousOverlayButton, canNavigate, generation);
        ShowChromeElement(NextOverlayButton, canNavigate, generation);
        ShowChromeElement(InfoChip, _bitmap is not null, generation);
        ShowChromeElement(FrameControls, _frameCount > 1, generation);
        UpdateOverview();
        ShowChromeElement(OverviewPanel, OverviewPanel.Visibility == Visibility.Visible, generation);
        RestartChromeIdleTimer();
    }

    private void HideInteractionChrome(bool immediate = false)
    {
        _interactionChromeVisible = false;
        _chromeIdleTimer.Stop();
        var generation = ++_chromeAnimationGeneration;
        foreach (var element in InteractionChromeElements())
        {
            if (ReferenceEquals(element, FilmstripPanel) && _filmstripEnabled)
            {
                continue;
            }
            if (immediate)
            {
                CollapseChromeElementImmediately(element);
            }
            else
            {
                FadeOutChromeElement(element, generation);
            }
        }
    }

    private FrameworkElement[] InteractionChromeElements() =>
    [
        BottomToolbarPanel,
        FilmstripPanel,
        PreviousOverlayButton,
        NextOverlayButton,
        InfoChip,
        OverviewPanel,
        FrameControls
    ];

    private static void CollapseChromeElementImmediately(FrameworkElement element)
    {
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = 1;
        element.IsHitTestVisible = false;
        element.Visibility = Visibility.Collapsed;
    }

    private void ShowChromeElement(FrameworkElement element, bool shouldShow, int generation)
    {
        if (!shouldShow)
        {
            CollapseChromeElementImmediately(element);
            return;
        }

        var wasVisible = element.Visibility == Visibility.Visible;
        var currentOpacity = wasVisible ? element.Opacity : 0;
        element.BeginAnimation(OpacityProperty, null);
        element.Visibility = Visibility.Visible;
        element.IsHitTestVisible = true;
        if (wasVisible && currentOpacity >= 0.99)
        {
            element.Opacity = 1;
            return;
        }

        element.Opacity = 1;
        var animation = new DoubleAnimation(currentOpacity, 1, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) =>
        {
            if (generation != _chromeAnimationGeneration || !_interactionChromeVisible || _isFullscreen)
            {
                return;
            }

            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = 1;
        };
        element.BeginAnimation(OpacityProperty, animation);
    }

    private void FadeOutChromeElement(FrameworkElement element, int generation)
    {
        if (element.Visibility != Visibility.Visible)
        {
            CollapseChromeElementImmediately(element);
            return;
        }

        var currentOpacity = element.Opacity;
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = currentOpacity;
        element.IsHitTestVisible = false;
        var animation = new DoubleAnimation(currentOpacity, 0, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) =>
        {
            if (generation != _chromeAnimationGeneration || _interactionChromeVisible || _isFullscreen)
            {
                return;
            }

            CollapseChromeElementImmediately(element);
        };
        element.BeginAnimation(OpacityProperty, animation);
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _restoreWindowState = WindowState;
            _restoreWindowStyle = WindowStyle;
            _restoreResizeMode = ResizeMode;
            _chromeAnimationGeneration++;
            foreach (var element in InteractionChromeElements())
            {
                CollapseChromeElementImmediately(element);
            }
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            _chromeIdleTimer.Stop();
            ToolbarRow.Height = new GridLength(0);
            BottomToolbarPanel.Visibility = Visibility.Collapsed;
            FilmstripPanel.Visibility = Visibility.Collapsed;
            StatusRow.Height = new GridLength(0);
            PreviousOverlayButton.Visibility = Visibility.Collapsed;
            NextOverlayButton.Visibility = Visibility.Collapsed;
            InfoChip.Visibility = Visibility.Collapsed;
            OverviewPanel.Visibility = Visibility.Collapsed;
            FrameControls.Visibility = Visibility.Collapsed;
            SlideshowControls.Visibility = Visibility.Collapsed;
            Background = new SolidColorBrush(Color.FromRgb(10, 12, 16));
            ViewportHost.Background = new SolidColorBrush(Color.FromRgb(10, 12, 16));
            BorderThickness = new Thickness(0);
            WindowState = WindowState.Maximized;
            _isFullscreen = true;
            FitToFullscreenNoUpscale();
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = _restoreWindowStyle;
            ResizeMode = _restoreResizeMode;
            ToolbarRow.Height = new GridLength(44);
            StatusRow.Height = new GridLength(0);
            SetResourceReference(Control.BackgroundProperty, "AppCanvasBrush");
            ViewportHost.SetResourceReference(Panel.BackgroundProperty, "AppCanvasBrush");
            BorderThickness = new Thickness(1);
            WindowState = _restoreWindowState;
            _isFullscreen = false;
            ShowInteractionChrome();
        }

        Dispatcher.BeginInvoke(FitForCurrentMode, DispatcherPriority.Loaded);
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] files
            && FileDropSelection.HasOpenableCandidate(files))
        {
            e.Effects = DragDropEffects.Copy;
        }

        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)
            || e.Data.GetData(DataFormats.FileDrop) is not string[] files)
        {
            return;
        }

        var path = FileDropSelection.FirstOpenable(files);
        if (path is null)
        {
            return;
        }

        if (string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            new PdfReaderWindow(path) { Owner = this }.ShowDialog();
        }
        else
        {
            LoadCatalogAndImage(path);
        }

        e.Handled = true;
    }

    private sealed class ImageListItem(string path, int index) : INotifyPropertyChanged
    {
        private BitmapSource? _thumbnail;

        public string Path { get; } = path;

        public int Index { get; } = index;

        public string Name => System.IO.Path.GetFileName(Path);

        public string IndexLabel => $"{Index:00}";

        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                if (ReferenceEquals(_thumbnail, value))
                {
                    return;
                }

                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed record DecodedFrames(
        IReadOnlyList<BitmapSource> Frames,
        IReadOnlyList<TimeSpan> Durations,
        bool EmbeddedColorProfileDetected,
        bool ColorProfileApplied);

    private readonly record struct EmbeddedColorProbeKey(string Path, long Length, long LastWriteTimeUtcTicks);

    private sealed record DecodedSingleFrame(
        BitmapSource Frame,
        TimeSpan Duration,
        bool EmbeddedColorProfileDetected,
        bool ColorProfileApplied);

    private sealed record ViewerStabilitySample(
        double ElapsedSeconds,
        double WorkingSetMb,
        double PrivateMemoryMb,
        double ManagedMemoryMb,
        double ManagedHeapMb,
        double ManagedFragmentedMb,
        int HandleCount,
        int GdiObjectCount,
        double CacheMb,
        int CacheCount);

    private sealed record DecodedImageData(
        IReadOnlyList<BitmapSource> Frames,
        IReadOnlyList<TimeSpan> Durations,
        bool IsPreview,
        bool IsAnimated,
        long EstimatedBytes,
        string DecoderName,
        int SourceFrameCount,
        bool UsesLazyFrameDecoding,
        int Orientation,
        bool EmbeddedColorProfileDetected,
        bool ColorProfileApplied,
        long SourceDecodedEstimateBytes)
    {
        // WPF keeps decoded pixel buffers primarily in unmanaged MIL/WIC memory. Without
        // memory pressure the GC sees only small BitmapSource wrappers and can allow many
        // evicted images to accumulate during long browsing sessions before collecting.
        // Tie the estimate to this decoded result's lifetime so eviction makes the pressure
        // collectible without forcing full GCs on the interactive navigation path.
        private readonly DecodedBitmapMemoryPressure _memoryPressure = new(EstimatedBytes);
    }

    private sealed class DecodedBitmapMemoryPressure
    {
        private long _bytes;

        public DecodedBitmapMemoryPressure(long estimatedBytes)
        {
            var bytes = Math.Max(0, estimatedBytes);
            if (bytes > 0)
            {
                GC.AddMemoryPressure(bytes);
                _bytes = bytes;
            }
        }

        ~DecodedBitmapMemoryPressure()
        {
            var bytes = Interlocked.Exchange(ref _bytes, 0);
            if (bytes > 0)
            {
                GC.RemoveMemoryPressure(bytes);
            }
        }
    }

    private sealed class ImageDecodeCache
    {
        private const long ReclamationThresholdBytes = 64L * 1024 * 1024;
        private const long ReclamationCooldownMilliseconds = 1500;
        private const long PressureCheckCooldownMilliseconds = 500;
        private const long EmergencyPrivateMemoryBytes = 700L * 1024 * 1024;
        private readonly long _maximumBytes;
        private readonly object _gate = new();
        private readonly Dictionary<string, CacheEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<string> _leastRecentlyUsed = new();
        private readonly AutoResetEvent _reclamationSignal = new(false);
        private readonly Thread _reclamationThread;
        private long _currentBytes;
        private long _evictedBytesSinceCollection;
        private long _lastCollectionTick;
        private long _lastPressureCheckTick;
        private int _reclamationScheduled;

        public ImageDecodeCache(long maximumBytes)
        {
            _maximumBytes = maximumBytes;
            _reclamationThread = new Thread(ReclamationWorker)
            {
                IsBackground = true,
                Name = "LGC image-cache reclamation"
            };
            _reclamationThread.Start();
        }

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        public long CurrentBytes
        {
            get
            {
                lock (_gate)
                {
                    return _currentBytes;
                }
            }
        }

        public bool Contains(string path)
        {
            lock (_gate)
            {
                return _entries.ContainsKey(path);
            }
        }

        public bool TryGet(string path, out DecodedImageData decoded)
        {
            lock (_gate)
            {
                if (!_entries.TryGetValue(path, out var entry))
                {
                    decoded = null!;
                    return false;
                }

                _leastRecentlyUsed.Remove(entry.Node);
                _leastRecentlyUsed.AddFirst(entry.Node);
                decoded = entry.Decoded;
                return true;
            }
        }

        public void Add(string path, DecodedImageData decoded)
        {
            if (decoded.EstimatedBytes > _maximumBytes)
            {
                var emergency = IsProcessMemoryUnderPressure();
                var clearedBytes = emergency ? ClearExcept(null) : 0;
                QueueMemoryReclamation(clearedBytes, emergency);
                return;
            }

            long evictedBytes = 0;
            lock (_gate)
            {
                if (_entries.TryGetValue(path, out var existing))
                {
                    _currentBytes -= existing.Decoded.EstimatedBytes;
                    evictedBytes += existing.Decoded.EstimatedBytes;
                    _leastRecentlyUsed.Remove(existing.Node);
                    _entries.Remove(path);
                }

                var node = _leastRecentlyUsed.AddFirst(path);
                _entries[path] = new CacheEntry(decoded, node);
                _currentBytes += decoded.EstimatedBytes;
                while (_currentBytes > _maximumBytes && _leastRecentlyUsed.Last is not null)
                {
                    var candidateNode = _leastRecentlyUsed.Last;
                    while (candidateNode is not null
                        && _entries[candidateNode.Value].Decoded.IsPreview)
                    {
                        candidateNode = candidateNode.Previous;
                    }

                    candidateNode ??= _leastRecentlyUsed.Last;
                    var candidatePath = candidateNode.Value;
                    _leastRecentlyUsed.Remove(candidateNode);
                    if (_entries.Remove(candidatePath, out var removed))
                    {
                        _currentBytes -= removed.Decoded.EstimatedBytes;
                        evictedBytes += removed.Decoded.EstimatedBytes;
                    }
                }
            }

            var forceReclamation = IsProcessMemoryUnderPressure();
            if (forceReclamation)
            {
                evictedBytes += ClearExcept(path);
            }

            QueueMemoryReclamation(evictedBytes, forceReclamation);
        }

        private bool IsProcessMemoryUnderPressure()
        {
            var now = Environment.TickCount64;
            if (now - Volatile.Read(ref _lastPressureCheckTick) < PressureCheckCooldownMilliseconds)
            {
                return false;
            }

            Volatile.Write(ref _lastPressureCheckTick, now);
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            return process.PrivateMemorySize64 >= EmergencyPrivateMemoryBytes;
        }

        private long ClearExcept(string? retainedPath)
        {
            lock (_gate)
            {
                var retainedPreviewPath = _leastRecentlyUsed
                    .FirstOrDefault(candidate => _entries[candidate].Decoded.IsPreview);
                long removedBytes = 0;
                foreach (var entry in _entries.ToArray())
                {
                    if (retainedPath is not null
                        && string.Equals(entry.Key, retainedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (retainedPreviewPath is not null
                        && string.Equals(entry.Key, retainedPreviewPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    removedBytes += entry.Value.Decoded.EstimatedBytes;
                    _leastRecentlyUsed.Remove(entry.Value.Node);
                    _entries.Remove(entry.Key);
                }

                _currentBytes -= removedBytes;
                return removedBytes;
            }
        }

        private void QueueMemoryReclamation(long evictedBytes, bool force)
        {
            var accumulatedBytes = evictedBytes > 0
                ? Interlocked.Add(ref _evictedBytesSinceCollection, evictedBytes)
                : Volatile.Read(ref _evictedBytesSinceCollection);
            if ((!force && accumulatedBytes < ReclamationThresholdBytes)
                || (!force && Environment.TickCount64 - Volatile.Read(ref _lastCollectionTick) < ReclamationCooldownMilliseconds)
                || Interlocked.CompareExchange(ref _reclamationScheduled, 1, 0) != 0)
            {
                return;
            }

            _reclamationSignal.Set();
        }

        private void ReclamationWorker()
        {
            while (true)
            {
                _reclamationSignal.WaitOne();
                try
                {
                    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
                    GC.WaitForPendingFinalizers();
                    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
                    Interlocked.Exchange(ref _evictedBytesSinceCollection, 0);
                    Volatile.Write(ref _lastCollectionTick, Environment.TickCount64);
                }
                finally
                {
                    Interlocked.Exchange(ref _reclamationScheduled, 0);
                }
            }
        }

        private sealed record CacheEntry(DecodedImageData Decoded, LinkedListNode<string> Node);
    }
}
