using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LgcViewer.Core;
using Microsoft.Win32;

namespace LgcViewer.App;

public partial class ImageCollageWindow : Window
{
    private bool _loaded;
    private bool _busy;
    private bool _qaMode;
    private Exception? _lastError;
    private Task _initializationTask = Task.CompletedTask;
    private ImageCollageLayoutResult? _lastPreviewLayout;
    private IReadOnlyDictionary<string, string>? _qaSourceHashesBefore;
    private IReadOnlyDictionary<string, string>? _qaSourceHashesAfter;
    private IReadOnlyList<QaCollageOutput>? _qaOutputs;

    public ObservableCollection<ImagePdfItem> ImageItems { get; } = [];

    public ImageCollageWindow(IReadOnlyList<string>? startupPaths = null)
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            _loaded = true;
            UpdateOptionVisibility();
            AddImages(startupPaths ?? []);
            if (ImageItems.Count > 0)
            {
                _initializationTask = GeneratePreviewAsync();
                await _initializationTask;
            }
        };
    }

    private void AddImagesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "添加要拼接的图片",
            Filter = $"支持的图片|{ImageFileCatalog.OpenDialogPattern}|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            AddImages(dialog.FileNames);
        }
    }

    private void AddImages(IEnumerable<string> paths)
    {
        var existing = ImageItems.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        var skipped = 0;
        foreach (var candidate in ExpandPaths(paths))
        {
            if (!File.Exists(candidate) || !ImageFileCatalog.IsSupported(candidate))
            {
                skipped++;
                continue;
            }

            var fullPath = Path.GetFullPath(candidate);
            if (!existing.Add(fullPath))
            {
                skipped++;
                continue;
            }

            ImageItems.Add(new ImagePdfItem(fullPath, ImageItems.Count + 1));
            added++;
        }

        RenumberItems();
        UpdateInputState();
        MarkPreviewStale();
        StatusText.Text = added > 0
            ? $"已添加 {added} 张图片{(skipped > 0 ? $"，跳过 {skipped} 项" : string.Empty)}"
            : skipped > 0
                ? "未添加新图片：文件重复、缺失或格式暂不支持。"
                : StatusText.Text;
    }

    private static IEnumerable<string> ExpandPaths(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            if (File.Exists(path))
            {
                yield return path;
            }
            else if (Directory.Exists(path))
            {
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly)
                        .OrderBy(candidate => Path.GetFileName(candidate) ?? string.Empty, NaturalStringComparer.CurrentCultureIgnoreCase)
                        .ToArray();
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var file in files)
                {
                    yield return file;
                }
            }
        }
    }

    private void RemoveSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ImageList.SelectedItems.Cast<ImagePdfItem>().ToArray();
        foreach (var item in selected)
        {
            ImageItems.Remove(item);
        }
        RenumberItems();
        UpdateInputState();
        MarkPreviewStale();
        StatusText.Text = selected.Length == 0 ? "请先选择要移除的图片。" : $"已移除 {selected.Length} 张图片";
    }

    private void MoveUpButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ImageList.SelectedItems.Cast<ImagePdfItem>().ToHashSet();
        for (var index = 1; index < ImageItems.Count; index++)
        {
            if (selected.Contains(ImageItems[index]) && !selected.Contains(ImageItems[index - 1]))
            {
                ImageItems.Move(index, index - 1);
            }
        }
        RestoreSelection(selected);
    }

    private void MoveDownButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ImageList.SelectedItems.Cast<ImagePdfItem>().ToHashSet();
        for (var index = ImageItems.Count - 2; index >= 0; index--)
        {
            if (selected.Contains(ImageItems[index]) && !selected.Contains(ImageItems[index + 1]))
            {
                ImageItems.Move(index, index + 1);
            }
        }
        RestoreSelection(selected);
    }

    private void RestoreSelection(HashSet<ImagePdfItem> selected)
    {
        RenumberItems();
        ImageList.SelectedItems.Clear();
        foreach (var item in ImageItems.Where(selected.Contains))
        {
            ImageList.SelectedItems.Add(item);
        }
        MarkPreviewStale();
        StatusText.Text = selected.Count == 0 ? "请先选择要调整顺序的图片。" : "图片顺序已调整，请重新生成预览。";
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        ImageItems.Clear();
        PreviewImage.Source = null;
        _lastPreviewLayout = null;
        UpdateInputState();
        MarkPreviewStale();
        StatusText.Text = "图片列表已清空";
    }

    private void RenumberItems()
    {
        for (var index = 0; index < ImageItems.Count; index++)
        {
            ImageItems[index].Order = index + 1;
        }
    }

    private void UpdateInputState()
    {
        InputSummaryText.Text = ImageItems.Count == 0 ? "尚未添加图片" : $"共 {ImageItems.Count} 张 · 按列表顺序拼接";
        ListEmptyState.Visibility = ImageItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewButton.IsEnabled = !_busy && ImageItems.Count > 0;
        ExportButton.IsEnabled = !_busy && ImageItems.Count > 0;
    }

    private void OptionsChanged(object sender, RoutedEventArgs e)
    {
        if (!_loaded)
        {
            return;
        }
        UpdateOptionVisibility();
        MarkPreviewStale();
        StatusText.Text = "参数已更改，请重新生成预览。";
    }

    private void UpdateOptionVisibility()
    {
        var modeIndex = LayoutModeCombo.SelectedIndex;
        TargetWidthText.IsEnabled = modeIndex is 0 or 2;
        TargetHeightText.IsEnabled = modeIndex is 1 or 2;
        TargetWidthLabel.Text = modeIndex == 2 ? "单格宽度(px)" : "输出宽度(px)";
        TargetHeightLabel.Text = modeIndex == 2 ? "单格高度(px)" : "输出高度(px)";
        GridColumnsPanel.Visibility = modeIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        CustomBackgroundText.IsEnabled = BackgroundCombo.SelectedIndex == 3;
    }

    private void MarkPreviewStale()
    {
        PreviewInfoChip.Visibility = Visibility.Collapsed;
    }

    private void QualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QualityText is not null)
        {
            QualityText.Text = Math.Round(e.NewValue).ToString();
        }
    }

    private async void PreviewButton_Click(object sender, RoutedEventArgs e) => await GeneratePreviewAsync();

    private async Task GeneratePreviewAsync()
    {
        if (_busy || ImageItems.Count == 0)
        {
            return;
        }

        try
        {
            _lastError = null;
            SetBusy(true, "正在生成拼接预览…");
            var result = await BuildCollageAsync(preview: true);
            PreviewImage.Source = result.Bitmap;
            PreviewEmptyState.Visibility = Visibility.Collapsed;
            _lastPreviewLayout = result.Layout;
            PreviewInfoText.Text = $"{result.Layout.CanvasWidth} × {result.Layout.CanvasHeight}px · {ImageItems.Count} 张";
            PreviewInfoChip.Visibility = Visibility.Visible;
            StatusText.Text = $"预览已生成 · 输出画布 {result.Layout.CanvasWidth}×{result.Layout.CanvasHeight}px";
        }
        catch (Exception error)
        {
            ShowError("生成预览失败", error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ImageItems.Count == 0)
        {
            return;
        }

        var extension = SelectedExtension();
        var dialog = new SaveFileDialog
        {
            Title = "导出拼接图",
            Filter = SelectedFilter(),
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"图片拼接_{DateTime.Now:yyyyMMdd_HHmm}{extension}"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            SetBusy(true, "正在导出拼接图…");
            var result = await ExportToPathAsync(dialog.FileName);
            StatusText.Text = $"已导出 {result.Layout.CanvasWidth}×{result.Layout.CanvasHeight}px · {dialog.FileName}";
            MessageBox.Show(this, $"拼接图已保存：\n{dialog.FileName}", "导出完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception error)
        {
            ShowError("导出失败", error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task<CollageBuildResult> ExportToPathAsync(string outputPath)
    {
        var fullOutputPath = Path.GetFullPath(outputPath);
        if (ImageItems.Any(item => string.Equals(Path.GetFullPath(item.Path), fullOutputPath, StringComparison.OrdinalIgnoreCase)))
        {
            throw new IOException("拼接结果不能覆盖任何源图片。");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
        var result = await BuildCollageAsync(preview: false);
        var quality = (int)Math.Round(QualitySlider.Value);
        await Task.Run(() => ImageEditEngine.Save(result.Bitmap, fullOutputPath, quality));
        return result;
    }

    private async Task<CollageBuildResult> BuildCollageAsync(bool preview)
    {
        var paths = ImageItems.Select(item => item.Path).ToArray();
        var sources = await Task.Run(() => paths.Select(ImageEditEngine.LoadFirstFrame).ToArray());
        var sizes = sources.Select(source => new PixelSize(source.PixelWidth, source.PixelHeight)).ToArray();
        var layout = ReadLayoutOptions().Calculate(sizes);
        var background = ReadBackground();
        var bitmap = preview
            ? ImageCollageEngine.ComposePreview(sources, layout, background, 1300, 1000)
            : ImageCollageEngine.Compose(sources, layout, background);
        return new CollageBuildResult(bitmap, layout, background);
    }

    private ImageCollageLayoutOptions ReadLayoutOptions()
    {
        var width = ParsePositiveInteger(TargetWidthText.Text, "宽度");
        var height = ParsePositiveInteger(TargetHeightText.Text, "高度");
        var gap = ParseNonNegativeInteger(GapText.Text, "图片间距");
        var padding = ParseNonNegativeInteger(PaddingText.Text, "外边距");
        var columns = ColumnsCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Content?.ToString(), out var value)
            ? value
            : throw new FormatException("宫格列数无效。");
        var mode = LayoutModeCombo.SelectedIndex switch
        {
            0 => ImageCollageLayoutMode.Vertical,
            1 => ImageCollageLayoutMode.Horizontal,
            2 => ImageCollageLayoutMode.Grid,
            _ => throw new FormatException("请选择拼接方式。")
        };
        return new ImageCollageLayoutOptions(mode, width, height, columns, gap, padding);
    }

    private Color ReadBackground()
    {
        return BackgroundCombo.SelectedIndex switch
        {
            0 => Colors.White,
            1 => Color.FromRgb(28, 28, 28),
            2 => Colors.Transparent,
            3 => ColorConverter.ConvertFromString(CustomBackgroundText.Text.Trim()) is Color color
                ? color
                : throw new FormatException("自定义背景色无效。"),
            _ => Colors.White
        };
    }

    private static int ParsePositiveInteger(string text, string fieldName)
    {
        if (!int.TryParse(text, out var value) || value <= 0)
        {
            throw new FormatException($"{fieldName}必须是大于 0 的整数。");
        }
        return value;
    }

    private static int ParseNonNegativeInteger(string text, string fieldName)
    {
        if (!int.TryParse(text, out var value) || value < 0)
        {
            throw new FormatException($"{fieldName}必须是大于或等于 0 的整数。");
        }
        return value;
    }

    private string SelectedExtension() => OutputFormatCombo.SelectedIndex switch
    {
        1 => ".jpg",
        2 => ".webp",
        3 => ".avif",
        4 => ".bmp",
        5 => ".tiff",
        _ => ".png"
    };

    private string SelectedFilter() => OutputFormatCombo.SelectedIndex switch
    {
        1 => "JPG 图片|*.jpg",
        2 => "WebP 图片|*.webp",
        3 => "AVIF 图片|*.avif",
        4 => "BMP 图片|*.bmp",
        5 => "TIFF 图片|*.tiff",
        _ => "PNG 图片|*.png"
    };

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ImageList.IsEnabled = !busy;
        PreviewButton.IsEnabled = !busy && ImageItems.Count > 0;
        ExportButton.IsEnabled = !busy && ImageItems.Count > 0;
        if (message is not null)
        {
            BusyText.Text = message;
            StatusText.Text = message;
        }
    }

    private void ShowError(string title, Exception error)
    {
        _lastError = new InvalidOperationException(title, error);
        StatusText.Text = $"{title}：{error.Message}";
        if (!_qaMode)
        {
            MessageBox.Show(this, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] paths
            && FileDropSelection.HasImageCandidate(paths)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            AddImages(files);
        }
    }

    public void EnableQaMode() => _qaMode = true;

    public async Task PrepareQaAsync()
    {
        await _initializationTask;
        if (_lastError is not null)
        {
            throw _lastError;
        }
        if (ImageItems.Count < 3)
        {
            throw new InvalidOperationException("图片拼接 QA 至少需要三张图片。");
        }
    }

    public async Task RunQaAsync(string outputDirectory)
    {
        await PrepareQaAsync();
        var fullDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(fullDirectory);
        _qaSourceHashesBefore = ImageItems.ToDictionary(item => item.Path, item => ComputeSha256(item.Path), StringComparer.OrdinalIgnoreCase);
        var outputs = new List<QaCollageOutput>();

        LayoutModeCombo.SelectedIndex = 0;
        TargetWidthText.Text = "720";
        GapText.Text = "12";
        PaddingText.Text = "20";
        BackgroundCombo.SelectedIndex = 0;
        OutputFormatCombo.SelectedIndex = 2;
        QualitySlider.Value = 91;
        outputs.Add(await ExportQaLayoutAsync("Vertical", Path.Combine(fullDirectory, "qa_vertical.webp")));

        LayoutModeCombo.SelectedIndex = 1;
        TargetHeightText.Text = "420";
        GapText.Text = "10";
        PaddingText.Text = "18";
        BackgroundCombo.SelectedIndex = 1;
        OutputFormatCombo.SelectedIndex = 0;
        outputs.Add(await ExportQaLayoutAsync("Horizontal", Path.Combine(fullDirectory, "qa_horizontal.png")));

        LayoutModeCombo.SelectedIndex = 2;
        TargetWidthText.Text = "360";
        TargetHeightText.Text = "260";
        ColumnsCombo.SelectedIndex = 1;
        GapText.Text = "18";
        PaddingText.Text = "24";
        BackgroundCombo.SelectedIndex = 3;
        CustomBackgroundText.Text = "#FFF4F6F8";
        OutputFormatCombo.SelectedIndex = 0;
        outputs.Add(await ExportQaLayoutAsync("Grid", Path.Combine(fullDirectory, "qa_grid.png")));

        _qaOutputs = outputs;
        _qaSourceHashesAfter = ImageItems.ToDictionary(item => item.Path, item => ComputeSha256(item.Path), StringComparer.OrdinalIgnoreCase);
        if (!_qaSourceHashesBefore.All(pair =>
                _qaSourceHashesAfter.TryGetValue(pair.Key, out var after) && string.Equals(pair.Value, after, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("拼接 QA 修改了源图片。");
        }

        await GeneratePreviewAsync();
        if (_lastError is not null)
        {
            throw _lastError;
        }
    }

    private async Task<QaCollageOutput> ExportQaLayoutAsync(string mode, string outputPath)
    {
        var result = await ExportToPathAsync(outputPath);
        var reopened = ImageEditEngine.LoadFirstFrame(outputPath);
        if (reopened.PixelWidth != result.Layout.CanvasWidth || reopened.PixelHeight != result.Layout.CanvasHeight)
        {
            throw new InvalidOperationException($"{mode} 拼接输出重新打开后尺寸不一致。");
        }
        return new QaCollageOutput(
            mode,
            outputPath,
            result.Layout.CanvasWidth,
            result.Layout.CanvasHeight,
            result.Layout.Placements.Count,
            new FileInfo(outputPath).Length,
            ComputeSha256(outputPath));
    }

    public void WriteQaReport(string outputPath)
    {
        if (_qaSourceHashesBefore is null || _qaSourceHashesAfter is null || _qaOutputs is null)
        {
            throw new InvalidOperationException("图片拼接 QA 尚未完成。");
        }
        var sourcePreserved = _qaSourceHashesBefore.All(pair =>
            _qaSourceHashesAfter.TryGetValue(pair.Key, out var after) && string.Equals(pair.Value, after, StringComparison.Ordinal));
        var report = new
        {
            status = "passed",
            inputCount = ImageItems.Count,
            orderedNames = ImageItems.Select(item => item.Name).ToArray(),
            sourcePreserved,
            layoutCount = _qaOutputs.Count,
            outputs = _qaOutputs,
            allOutputsReopenable = _qaOutputs.All(item => item.Width > 0 && item.Height > 0 && item.Bytes > 0),
            previewReady = PreviewImage.Source is BitmapSource && _lastPreviewLayout is not null,
            previewCanvasWidth = _lastPreviewLayout?.CanvasWidth,
            previewCanvasHeight = _lastPreviewLayout?.CanvasHeight,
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

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

internal sealed record CollageBuildResult(
    BitmapSource Bitmap,
    ImageCollageLayoutResult Layout,
    Color Background);

internal sealed record QaCollageOutput(
    string Mode,
    string Path,
    int Width,
    int Height,
    int PlacementCount,
    long Bytes,
    string Sha256);
