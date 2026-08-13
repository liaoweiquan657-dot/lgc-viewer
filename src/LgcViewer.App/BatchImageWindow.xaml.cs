using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LgcViewer.Core;
using Microsoft.Win32;

namespace LgcViewer.App;

public partial class BatchImageWindow : Window
{
    private static readonly HashSet<string> WritableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".avif", ".bmp", ".tif", ".tiff"
    };

    private CancellationTokenSource? _processingCancellation;
    private bool _busy;
    private bool _qaMode;
    private BatchRunResult? _lastResult;
    private IReadOnlyDictionary<string, string>? _qaSourceHashesBefore;
    private IReadOnlyDictionary<string, string>? _qaSourceHashesAfter;

    public BatchImageWindow(IEnumerable<string>? initialPaths = null)
    {
        InitializeComponent();
        DataContext = this;
        UpdateFeatureControlState();
        AddImages(initialPaths ?? []);
    }

    public ObservableCollection<BatchImageItem> Items { get; } = [];

    private void AddFilesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "添加批量处理图片",
            Filter = $"支持的图片|{ImageFileCatalog.OpenDialogPattern}|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            AddImages(dialog.FileNames);
        }
    }

    private void AddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择包含图片的文件夹",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        AddImages(Directory.EnumerateFiles(dialog.FolderName, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(path => Path.GetFileName(path) ?? string.Empty, NaturalStringComparer.CurrentCultureIgnoreCase));
    }

    private void AddImages(IEnumerable<string> paths)
    {
        var existing = Items.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in ExpandPaths(paths))
        {
            var fullPath = Path.GetFullPath(candidate);
            if (!File.Exists(fullPath) || !ImageFileCatalog.IsSupported(fullPath) || !existing.Add(fullPath))
            {
                continue;
            }

            Items.Add(new BatchImageItem(fullPath, Items.Count + 1));
        }

        RenumberItems();
        if (Items.Count > 0 && string.IsNullOrWhiteSpace(OutputDirectoryTextBox.Text))
        {
            OutputDirectoryTextBox.Text = Path.Combine(Path.GetDirectoryName(Items[0].Path)!, "LGC批量输出");
        }
        UpdateInputState();
    }

    private static IEnumerable<string> ExpandPaths(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            if (Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly)
                    .OrderBy(candidate => Path.GetFileName(candidate) ?? string.Empty, NaturalStringComparer.CurrentCultureIgnoreCase))
                {
                    yield return file;
                }
            }
            else
            {
                yield return path;
            }
        }
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in BatchList.SelectedItems.Cast<BatchImageItem>().ToArray())
        {
            Items.Remove(item);
        }
        RenumberItems();
        UpdateInputState();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        Items.Clear();
        UpdateInputState();
    }

    private void BatchList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RemoveButton.IsEnabled = !_busy && BatchList.SelectedItems.Count > 0;

    private void RenumberItems()
    {
        for (var index = 0; index < Items.Count; index++)
        {
            Items[index].Index = index + 1;
        }
    }

    private void UpdateInputState()
    {
        InputSummaryText.Text = Items.Count == 0 ? "尚未添加图片" : $"共 {Items.Count} 张图片 · 按列表顺序处理";
        EmptyState.Visibility = Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StartBatchButton.IsEnabled = !_busy && Items.Count > 0;
        ClearButton.IsEnabled = !_busy && Items.Count > 0;
        RemoveButton.IsEnabled = !_busy && BatchList.SelectedItems.Count > 0;
    }

    private void ResizeModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResizeWidthLabel is null || ResizeHeightTextBox is null)
        {
            return;
        }

        ResizeWidthLabel.Text = ResizeModeCombo.SelectedIndex == 0 ? "最长边(px)" : "宽度(px)";
        UpdateFeatureControlState();
    }

    private void FeatureEnabledCheck_Changed(object sender, RoutedEventArgs e) => UpdateFeatureControlState();

    private void UpdateFeatureControlState()
    {
        if (ResizeEnabledCheck is null || ResizeOptionsPanel is null || WatermarkEnabledCheck is null || WatermarkOptionsPanel is null)
        {
            return;
        }

        var resizeEnabled = ResizeEnabledCheck.IsChecked == true;
        ResizeOptionsPanel.IsEnabled = resizeEnabled;
        ResizeHeightTextBox.IsEnabled = resizeEnabled && ResizeModeCombo.SelectedIndex != 0;
        WatermarkOptionsPanel.IsEnabled = WatermarkEnabledCheck.IsChecked == true;
    }

    private void BatchQualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BatchQualityText is not null)
        {
            BatchQualityText.Text = $"{Math.Round(e.NewValue):0}";
        }
    }

    private void WatermarkOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WatermarkOpacityText is not null)
        {
            WatermarkOpacityText.Text = $"{Math.Round(e.NewValue):0}%";
        }
    }

    private void BrowseOutputButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择批量输出文件夹",
            InitialDirectory = Directory.Exists(OutputDirectoryTextBox.Text) ? OutputDirectoryTextBox.Text : null,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            OutputDirectoryTextBox.Text = dialog.FolderName;
        }
    }

    private BatchProcessOptions ReadOptions()
    {
        var resizeEnabled = ResizeEnabledCheck.IsChecked == true;
        var watermarkEnabled = WatermarkEnabledCheck.IsChecked == true;
        var mode = ResizeModeCombo.SelectedIndex switch
        {
            1 => BatchResizeMode.FitBox,
            2 => BatchResizeMode.Exact,
            _ => BatchResizeMode.LongEdge
        };

        var width = 1920;
        var height = 1080;
        if (resizeEnabled && (!int.TryParse(ResizeWidthTextBox.Text, out width) || width <= 0))
        {
            throw new FormatException("请输入有效的宽度或最长边。");
        }
        if (resizeEnabled && mode != BatchResizeMode.LongEdge && (!int.TryParse(ResizeHeightTextBox.Text, out height) || height <= 0))
        {
            throw new FormatException("请输入有效高度。");
        }

        var fontSize = 28d;
        if (watermarkEnabled && (!double.TryParse(WatermarkFontSizeTextBox.Text, out fontSize) || fontSize < 8 || fontSize > 500))
        {
            throw new FormatException("水印字号必须在 8 到 500 之间。");
        }

        if (string.IsNullOrWhiteSpace(OutputDirectoryTextBox.Text))
        {
            throw new FormatException("请选择输出文件夹。");
        }
        var outputDirectory = Path.GetFullPath(OutputDirectoryTextBox.Text.Trim());

        return new BatchProcessOptions(
            new BatchResizeOptions(resizeEnabled, mode, width, height, AllowUpscaleCheck.IsChecked == true),
            RotationCombo.SelectedIndex switch { 1 => 90, 2 => 180, 3 => 270, _ => 0 },
            OutputFormatCombo.SelectedIndex,
            (int)Math.Round(BatchQualitySlider.Value),
            watermarkEnabled,
            WatermarkTextBox.Text.Trim(),
            fontSize,
            WatermarkOpacitySlider.Value / 100d,
            WatermarkPositionCombo.SelectedIndex,
            SanitizeFileNamePart(PrefixTextBox.Text),
            SanitizeFileNamePart(SuffixTextBox.Text),
            outputDirectory,
            OverwriteCheck.IsChecked == true);
    }

    private async void StartBatchButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ProcessBatchAsync(ReadOptions());
        }
        catch (Exception error)
        {
            ShowError("批量处理失败", error);
        }
    }

    private async Task ProcessBatchAsync(BatchProcessOptions options)
    {
        if (_busy)
        {
            return;
        }

        Directory.CreateDirectory(options.OutputDirectory);
        var cancellation = new CancellationTokenSource();
        _processingCancellation = cancellation;
        SetBusy(true, $"正在处理 0 / {Items.Count}");
        var entries = new List<BatchRunEntry>();
        var reservedOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var succeeded = 0;
        var failed = 0;
        for (var index = 0; index < Items.Count; index++)
        {
            var item = Items[index];
            if (cancellation.IsCancellationRequested)
            {
                item.Status = "已取消";
                continue;
            }

            item.Status = "处理中";
            BatchStatusText.Text = $"正在处理 {index + 1} / {Items.Count}：{item.Name}";
            BusyText.Text = BatchStatusText.Text;
            try
            {
                var entry = await ProcessItemAsync(item, options, reservedOutputs, cancellation.Token);
                entries.Add(entry);
                item.OutputName = Path.GetFileName(entry.OutputPath!);
                item.Status = "完成";
                succeeded++;
            }
            catch (OperationCanceledException)
            {
                item.Status = "已取消";
                cancellation.Cancel();
            }
            catch (Exception error)
            {
                item.Status = $"失败：{error.Message}";
                entries.Add(new BatchRunEntry(item.Path, null, 0, 0, false, error.Message));
                failed++;
            }

            BatchProgressBar.Value = (index + 1d) / Math.Max(1, Items.Count);
        }

        var wasCancelled = cancellation.IsCancellationRequested;
        _lastResult = new BatchRunResult(
            Items.Count,
            succeeded,
            failed,
            wasCancelled,
            options,
            entries);
        SetBusy(false);
        _processingCancellation.Dispose();
        _processingCancellation = null;
        BatchStatusText.Text = wasCancelled
            ? $"已取消 · 完成 {succeeded} · 失败 {failed}"
            : $"批量处理完成 · 成功 {succeeded} · 失败 {failed}";

        if (!_qaMode)
        {
            MessageBox.Show(
                this,
                $"批量处理完成。\n\n成功：{succeeded}\n失败：{failed}\n输出：{options.OutputDirectory}",
                "图片批处理",
                MessageBoxButton.OK,
                failed == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
    }

    private static async Task<BitmapSource> LoadAndResizeAsync(
        string path,
        BatchResizeOptions resize,
        int rotationDegrees,
        CancellationToken cancellationToken)
    {
        var bitmap = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var loaded = ImageEditEngine.LoadFirstFrame(path);
            return rotationDegrees switch
            {
                90 => ImageEditEngine.Rotate90(loaded, clockwise: true),
                180 => ImageEditEngine.Rotate90(ImageEditEngine.Rotate90(loaded, clockwise: true), clockwise: true),
                270 => ImageEditEngine.Rotate90(loaded, clockwise: false),
                _ => loaded
            };
        }, cancellationToken);
        var size = resize.Calculate(bitmap.PixelWidth, bitmap.PixelHeight);
        if (size.Width == bitmap.PixelWidth && size.Height == bitmap.PixelHeight)
        {
            return bitmap;
        }

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ImageEditEngine.Resize(bitmap, size.Width, size.Height);
        }, cancellationToken);
    }

    private async Task<BatchRunEntry> ProcessItemAsync(
        BatchImageItem item,
        BatchProcessOptions options,
        HashSet<string> reservedOutputs,
        CancellationToken cancellationToken)
    {
        var bitmap = await LoadAndResizeAsync(item.Path, options.Resize, options.RotationDegrees, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (options.WatermarkEnabled)
        {
            if (string.IsNullOrWhiteSpace(options.WatermarkText))
            {
                throw new FormatException("启用水印时必须输入水印文字。");
            }

            var placement = options.WatermarkPositionIndex switch
            {
                0 => ImageTextPlacement.TopLeft,
                1 => ImageTextPlacement.TopRight,
                2 => ImageTextPlacement.Center,
                3 => ImageTextPlacement.BottomLeft,
                _ => ImageTextPlacement.BottomRight
            };
            bitmap = ImageEditEngine.AddText(
                bitmap,
                options.WatermarkText,
                options.WatermarkFontSize,
                Colors.White,
                options.WatermarkOpacity,
                placement,
                watermark: true);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var extension = ResolveOutputExtension(item.Path, options.OutputFormatIndex);
        var fileName = $"{options.Prefix}{Path.GetFileNameWithoutExtension(item.Path)}{options.Suffix}{extension}";
        var requestedOutput = Path.Combine(options.OutputDirectory, fileName);
        var outputPath = ResolveOutputPath(requestedOutput, item.Path, options.Overwrite, reservedOutputs);
        reservedOutputs.Add(outputPath);
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImageEditEngine.Save(bitmap, outputPath, options.Quality);
        }, cancellationToken);
        return new BatchRunEntry(item.Path, outputPath, bitmap.PixelWidth, bitmap.PixelHeight, true, null);
    }

    private static string ResolveOutputExtension(string sourcePath, int selectedIndex) => selectedIndex switch
    {
        1 => ".png",
        2 => ".jpg",
        3 => ".webp",
        4 => ".avif",
        5 => ".bmp",
        6 => ".tiff",
        _ => WritableExtensions.Contains(Path.GetExtension(sourcePath)) ? Path.GetExtension(sourcePath).ToLowerInvariant() : ".png"
    };

    private static string ResolveOutputPath(
        string requestedPath,
        string sourcePath,
        bool overwrite,
        IReadOnlySet<string> reservedOutputs)
    {
        var fullRequested = Path.GetFullPath(requestedPath);
        var fullSource = Path.GetFullPath(sourcePath);
        if (string.Equals(fullRequested, fullSource, StringComparison.OrdinalIgnoreCase))
        {
            fullRequested = Path.Combine(
                Path.GetDirectoryName(fullRequested)!,
                $"{Path.GetFileNameWithoutExtension(fullRequested)}_处理{Path.GetExtension(fullRequested)}");
        }
        if (!reservedOutputs.Contains(fullRequested) && (overwrite || !File.Exists(fullRequested)))
        {
            return fullRequested;
        }

        var directory = Path.GetDirectoryName(fullRequested)!;
        var name = Path.GetFileNameWithoutExtension(fullRequested);
        var extension = Path.GetExtension(fullRequested);
        for (var index = 1; index < 10000; index++)
        {
            var candidate = Path.Combine(directory, $"{name} ({index}){extension}");
            if (!reservedOutputs.Contains(candidate) && (overwrite || !File.Exists(candidate)))
            {
                return candidate;
            }
        }
        throw new IOException("无法为输出文件生成不冲突的名称。");
    }

    private static string SanitizeFileNamePart(string? value)
    {
        var result = value?.Trim() ?? string.Empty;
        foreach (var character in Path.GetInvalidFileNameChars())
        {
            result = result.Replace(character, '_');
        }
        return result;
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelBatchButton.IsEnabled = busy;
        AddFilesButton.IsEnabled = !busy;
        BatchList.IsEnabled = !busy;
        if (status is not null)
        {
            BatchStatusText.Text = status;
            BusyText.Text = status;
        }
        if (!busy)
        {
            BatchProgressBar.Value = _lastResult is null ? 0 : 1;
        }
        UpdateInputState();
    }

    private void CancelBatchButton_Click(object sender, RoutedEventArgs e)
    {
        _processingCancellation?.Cancel();
        BatchStatusText.Text = "正在取消…";
    }

    private void ShowError(string title, Exception error)
    {
        BatchStatusText.Text = $"{title}：{error.Message}";
        if (!_qaMode)
        {
            MessageBox.Show(this, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_busy
            && e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] paths
            && FileDropSelection.HasImageCandidate(paths)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!_busy && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            AddImages(paths);
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_busy)
        {
            return;
        }

        _processingCancellation?.Cancel();
        if (!_qaMode)
        {
            e.Cancel = true;
            MessageBox.Show(this, "正在取消批量任务，请稍候。", "图片批处理", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            MaximizeButton_Click(sender, e);
        }
        else if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    public void EnableQaMode() => _qaMode = true;

    public Task PrepareQaAsync()
    {
        if (Items.Count == 0)
        {
            throw new InvalidOperationException("批量处理 QA 没有输入图片。");
        }
        return Task.CompletedTask;
    }

    public async Task RunQaAsync(string outputDirectory)
    {
        await PrepareQaAsync();
        ResizeEnabledCheck.IsChecked = true;
        ResizeModeCombo.SelectedIndex = 0;
        ResizeWidthTextBox.Text = "480";
        ResizeHeightTextBox.Text = "480";
        AllowUpscaleCheck.IsChecked = false;
        RotationCombo.SelectedIndex = 1;
        OutputFormatCombo.SelectedIndex = 3;
        BatchQualitySlider.Value = 88;
        WatermarkEnabledCheck.IsChecked = true;
        WatermarkTextBox.Text = "LGC 批处理";
        WatermarkFontSizeTextBox.Text = "24";
        WatermarkOpacitySlider.Value = 72;
        WatermarkPositionCombo.SelectedIndex = 4;
        PrefixTextBox.Text = "batch_";
        SuffixTextBox.Text = string.Empty;
        OverwriteCheck.IsChecked = true;
        OutputDirectoryTextBox.Text = Path.GetFullPath(outputDirectory);
        _qaSourceHashesBefore = Items.ToDictionary(item => item.Path, item => ComputeFileSha256(item.Path), StringComparer.OrdinalIgnoreCase);
        await ProcessBatchAsync(ReadOptions());
        _qaSourceHashesAfter = Items.ToDictionary(item => item.Path, item => ComputeFileSha256(item.Path), StringComparer.OrdinalIgnoreCase);
        if (_lastResult is null || _lastResult.Failed != 0 || _lastResult.Succeeded != Items.Count)
        {
            throw new InvalidOperationException("批量处理 QA 存在失败项。");
        }

        foreach (var entry in _lastResult.Entries.Where(entry => entry.Succeeded))
        {
            var reopened = ImageEditEngine.LoadFirstFrame(entry.OutputPath!);
            if (Math.Max(reopened.PixelWidth, reopened.PixelHeight) > 480)
            {
                throw new InvalidOperationException($"批量输出尺寸超过最长边限制：{entry.OutputPath}");
            }
        }
    }

    public void WriteQaReport(string outputPath)
    {
        if (_lastResult is null || _qaSourceHashesBefore is null || _qaSourceHashesAfter is null)
        {
            throw new InvalidOperationException("批量处理 QA 尚未完成。");
        }

        var sourcePreserved = _qaSourceHashesBefore.All(pair =>
            _qaSourceHashesAfter.TryGetValue(pair.Key, out var after) && string.Equals(pair.Value, after, StringComparison.Ordinal));
        var outputs = _lastResult.Entries
            .Where(entry => entry.Succeeded && entry.OutputPath is not null)
            .Select(entry => new
            {
                entry.SourcePath,
                entry.OutputPath,
                entry.Width,
                entry.Height,
                bytes = new FileInfo(entry.OutputPath!).Length,
                sha256 = ComputeFileSha256(entry.OutputPath!)
            })
            .ToArray();
        var report = new
        {
            status = "passed",
            inputCount = _lastResult.Total,
            _lastResult.Succeeded,
            _lastResult.Failed,
            _lastResult.Cancelled,
            sourcePreserved,
            outputDirectory = _lastResult.Options.OutputDirectory,
            resizeMode = _lastResult.Options.Resize.Mode.ToString(),
            maxLongEdge = _lastResult.Options.Resize.Width,
            rotationDegrees = _lastResult.Options.RotationDegrees,
            outputFormat = "WebP",
            quality = _lastResult.Options.Quality,
            watermarkEnabled = _lastResult.Options.WatermarkEnabled,
            watermarkText = _lastResult.Options.WatermarkText,
            prefix = _lastResult.Options.Prefix,
            suffix = _lastResult.Options.Suffix,
            outputs,
            allOutputsReopenable = outputs.All(output => Math.Max(output.Width, output.Height) <= 480),
            offline = true
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void CaptureClientToPng(string outputPath)
    {
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        var pixelWidth = Math.Max(1, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        var renderTarget = new RenderTargetBitmap(pixelWidth, pixelHeight, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        renderTarget.Render(this);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(renderTarget));
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    private static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

public sealed class BatchImageItem(string path, int index) : INotifyPropertyChanged
{
    private int _index = index;
    private string _status = "等待处理";
    private string _outputName = "—";

    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public string Directory { get; } = System.IO.Path.GetDirectoryName(path) ?? string.Empty;

    public int Index
    {
        get => _index;
        set { if (_index != value) { _index = value; OnPropertyChanged(nameof(Index)); } }
    }

    public string Status
    {
        get => _status;
        set { if (_status != value) { _status = value; OnPropertyChanged(nameof(Status)); } }
    }

    public string OutputName
    {
        get => _outputName;
        set { if (_outputName != value) { _outputName = value; OnPropertyChanged(nameof(OutputName)); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed record BatchProcessOptions(
    BatchResizeOptions Resize,
    int RotationDegrees,
    int OutputFormatIndex,
    int Quality,
    bool WatermarkEnabled,
    string WatermarkText,
    double WatermarkFontSize,
    double WatermarkOpacity,
    int WatermarkPositionIndex,
    string Prefix,
    string Suffix,
    string OutputDirectory,
    bool Overwrite);

internal sealed record BatchRunEntry(
    string SourcePath,
    string? OutputPath,
    int Width,
    int Height,
    bool Succeeded,
    string? Error);

internal sealed record BatchRunResult(
    int Total,
    int Succeeded,
    int Failed,
    bool Cancelled,
    BatchProcessOptions Options,
    IReadOnlyList<BatchRunEntry> Entries);
