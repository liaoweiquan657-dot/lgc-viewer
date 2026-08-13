using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LgcViewer.Core;
using LgcViewer.Pdf;
using Microsoft.Win32;

namespace LgcViewer.App;

public partial class ImageToPdfWindow : Window
{
    private readonly ImagePdfCompositionService _compositionService = new();
    private readonly PdfPreviewRenderer _previewRenderer = new();
    private readonly IReadOnlyList<string> _startupPaths;
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "LgcViewer", "ImagePdf", Guid.NewGuid().ToString("N"));
    private string? _previewPdfPath;
    private int _previewPageCount;
    private int _previewPageIndex;
    private bool _busy;
    private bool _previewNavigationBusy;
    private bool _qaMode;
    private Exception? _lastError;
    private Task _initializationTask = Task.CompletedTask;
    private ImagePdfCompositionResult? _lastResult;
    private ImagePdfCompositionResult? _qaExportResult;
    private readonly List<PreviewNavigationQaState> _qaNavigationStates = [];

    public ObservableCollection<ImagePdfItem> ImageItems { get; } = [];

    public ImageToPdfWindow(IReadOnlyList<string>? startupPaths = null)
    {
        InitializeComponent();
        _startupPaths = startupPaths ?? [];
        Loaded += ImageToPdfWindow_Loaded;
        Closed += ImageToPdfWindow_Closed;
    }

    private async void ImageToPdfWindow_Loaded(object sender, RoutedEventArgs e)
    {
        AddImages(_startupPaths);
        if (ImageItems.Count > 0)
        {
            _initializationTask = GeneratePreviewAsync();
            await _initializationTask;
        }
    }

    private void AddImagesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "添加图片",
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
        foreach (var candidate in FileDropSelection.ResolveImages(paths))
        {
            var fullPath = candidate;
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
        if (added > 0)
        {
            StatusText.Text = $"已添加 {added} 张图片{(skipped > 0 ? $"，跳过 {skipped} 项" : string.Empty)}";
        }
        else if (skipped > 0)
        {
            StatusText.Text = "未添加新图片：文件重复、缺失或格式暂不支持。";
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

        StatusText.Text = selected.Count == 0 ? "请先选择要调整顺序的图片。" : "图片顺序已调整";
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        ImageItems.Clear();
        PreviewImage.Source = null;
        PreviewEmptyState.Visibility = Visibility.Visible;
        _previewPageCount = 0;
        _previewPageIndex = 0;
        _lastResult = null;
        DeleteFile(_previewPdfPath);
        _previewPdfPath = null;
        UpdateInputState();
        UpdatePreviewNavigation();
        StatusText.Text = "图片列表已清空";
    }

    private async void PreviewButton_Click(object sender, RoutedEventArgs e) => await GeneratePreviewAsync();

    private async Task GeneratePreviewAsync()
    {
        if (ImageItems.Count == 0 || _busy)
        {
            return;
        }

        try
        {
            _lastError = null;
            SetBusy(true, "正在生成图片拼版预览…");
            var nextPreviewPath = Path.Combine(_tempRoot, $"preview-{Guid.NewGuid():N}.pdf");
            var result = await CreatePdfAsync(nextPreviewPath);
            var oldPreviewPath = _previewPdfPath;
            _previewPdfPath = nextPreviewPath;
            _previewPageCount = result.OutputPageCount;
            _previewPageIndex = 0;
            _lastResult = result;
            DeleteFile(oldPreviewPath);
            await RenderPreviewPageAsync();
            StatusText.Text = $"预览完成 · {result.SourceImageCount} 张图片 → {result.OutputPageCount} 页 PDF";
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
        if (ImageItems.Count == 0 || _busy)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出图片拼版 PDF",
            Filter = "PDF 文件|*.pdf",
            AddExtension = true,
            DefaultExt = ".pdf",
            FileName = $"图片拼版_{DateTime.Now:yyyyMMdd_HHmm}.pdf"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            SetBusy(true, "正在导出图片拼版 PDF…");
            var result = await CreatePdfAsync(dialog.FileName);
            StatusText.Text = $"导出完成 · {result.SourceImageCount} 张图片 · {result.OutputPageCount} 页 · {result.OutputPath}";
            MessageBox.Show(this, $"图片拼版 PDF 已保存：\n{result.OutputPath}", "导出完成", MessageBoxButton.OK, MessageBoxImage.Information);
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

    private async Task<ImagePdfCompositionResult> CreatePdfAsync(string outputPath)
    {
        var inputPaths = ImageItems.Select(item => item.Path).ToArray();
        var options = ReadOptions();
        var normalizeDirectory = Path.Combine(_tempRoot, $"normalized-{Guid.NewGuid():N}");
        try
        {
            return await Task.Run(() =>
            {
                var normalized = ImagePngNormalizer.NormalizeMany(inputPaths, normalizeDirectory);
                return _compositionService.Compose(normalized, outputPath, options);
            });
        }
        finally
        {
            DeleteDirectory(normalizeDirectory);
        }
    }

    private async void PreviousPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy && !_previewNavigationBusy && _previewPageIndex > 0)
        {
            await NavigatePreviewAsync(_previewPageIndex - 1);
        }
    }

    private async void NextPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy && !_previewNavigationBusy && _previewPageIndex + 1 < _previewPageCount)
        {
            await NavigatePreviewAsync(_previewPageIndex + 1);
        }
    }

    private async Task NavigatePreviewAsync(int pageIndex)
    {
        _previewNavigationBusy = true;
        _previewPageIndex = pageIndex;
        UpdatePreviewNavigation();
        try
        {
            await RenderPreviewPageAsync();
        }
        finally
        {
            _previewNavigationBusy = false;
            UpdatePreviewNavigation();
        }
    }

    private async Task RenderPreviewPageAsync()
    {
        if (_previewPdfPath is null)
        {
            return;
        }

        var rendered = await Task.Run(() => _previewRenderer.Render(_previewPdfPath, _previewPageIndex, 1600, 1200));
        var bitmap = BitmapSource.Create(
            rendered.Width,
            rendered.Height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            rendered.BgraPixels,
            checked(rendered.Width * 4));
        bitmap.Freeze();
        PreviewImage.Source = bitmap;
        PreviewEmptyState.Visibility = Visibility.Collapsed;
        UpdatePreviewNavigation();
    }

    private PdfImpositionOptions ReadOptions()
    {
        var rows = ParseComboInteger(RowsCombo, "行数");
        var columns = ParseComboInteger(ColumnsCombo, "列数");
        var margin = ParseNonNegativeDouble(MarginText.Text, "边距");
        var gutter = ParseNonNegativeDouble(GutterText.Text, "间距");
        var paper = PaperCombo.SelectedIndex switch
        {
            0 => PdfPaperSize.A4,
            1 => PdfPaperSize.A3,
            2 => PdfPaperSize.Letter,
            _ => throw new InvalidOperationException("请选择纸张尺寸。")
        };
        var orientation = OrientationCombo.SelectedIndex == 0 ? PdfOrientation.Portrait : PdfOrientation.Landscape;
        return new PdfImpositionOptions(rows, columns, paper, orientation, margin, gutter, AutoRotateCheck.IsChecked == true);
    }

    private static int ParseComboInteger(ComboBox combo, string fieldName)
    {
        if (combo.SelectedItem is not ComboBoxItem item || !int.TryParse(item.Content?.ToString(), out var value))
        {
            throw new FormatException($"{fieldName}无效。");
        }

        return value;
    }

    private static double ParseNonNegativeDouble(string text, string fieldName)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) || value < 0)
        {
            throw new FormatException($"{fieldName}必须是大于或等于 0 的数字。");
        }

        return value;
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        PreviewButton.IsEnabled = !busy && ImageItems.Count > 0;
        ExportButton.IsEnabled = !busy && ImageItems.Count > 0;
        if (message is not null)
        {
            BusyText.Text = message;
            StatusText.Text = message;
        }

        UpdatePreviewNavigation();
    }

    private void UpdateInputState()
    {
        InputSummaryText.Text = ImageItems.Count == 0 ? "尚未添加图片" : $"共 {ImageItems.Count} 张 · 按列表顺序排版";
        PreviewButton.IsEnabled = !_busy && ImageItems.Count > 0;
        ExportButton.IsEnabled = !_busy && ImageItems.Count > 0;
    }

    private void UpdatePreviewNavigation()
    {
        PreviewPageText.Text = _previewPageCount == 0 ? "— / —" : $"{_previewPageIndex + 1} / {_previewPageCount}";
        PreviousPreviewButton.IsEnabled = !_busy && !_previewNavigationBusy && _previewPageIndex > 0;
        NextPreviewButton.IsEnabled = !_busy && !_previewNavigationBusy && _previewPageIndex + 1 < _previewPageCount;
    }

    private void RenumberItems()
    {
        for (var index = 0; index < ImageItems.Count; index++)
        {
            ImageItems[index].Order = index + 1;
        }
    }

    private void ShowError(string title, Exception error)
    {
        StatusText.Text = $"{title}：{error.Message}";
        _lastError = new InvalidOperationException(title, error);
        if (_qaMode)
        {
            return;
        }

        MessageBox.Show(this, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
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

    public async Task PrepareQaAsync()
    {
        await _initializationTask;
        if (_lastError is not null)
        {
            throw _lastError;
        }

        if (_previewPdfPath is null && ImageItems.Count > 0)
        {
            await GeneratePreviewAsync();
        }

        if (_lastError is not null)
        {
            throw _lastError;
        }

        _qaNavigationStates.Clear();
        RecordQaNavigationState();
        for (var pageIndex = 1; pageIndex < _previewPageCount; pageIndex++)
        {
            await NavigatePreviewAsync(pageIndex);
            RecordQaNavigationState();
        }
        if (_previewPageCount > 1)
        {
            await NavigatePreviewAsync(0);
        }
    }

    public void EnableQaMode() => _qaMode = true;

    public void ConfigureQaGrid(int rows, int columns)
    {
        RowsCombo.SelectedIndex = Math.Clamp(rows, 1, 6) - 1;
        ColumnsCombo.SelectedIndex = Math.Clamp(columns, 1, 6) - 1;
    }

    private void RecordQaNavigationState() => _qaNavigationStates.Add(new PreviewNavigationQaState(
        _previewPageIndex + 1,
        _previewPageCount,
        PreviousPreviewButton.IsEnabled,
        NextPreviewButton.IsEnabled,
        PreviewPageText.Text));

    public async Task ExportQaAsync(string outputPath)
    {
        _qaExportResult = await CreatePdfAsync(outputPath);
    }

    public void WriteQaReport(string outputPath)
    {
        var options = ReadOptions();
        var report = new
        {
            status = "passed",
            imageCount = ImageItems.Count,
            orderedNames = ImageItems.Select(item => item.Name).ToArray(),
            previewReady = _previewPdfPath is not null && File.Exists(_previewPdfPath),
            previewPageCount = _previewPageCount,
            previewRendered = PreviewImage.Source is BitmapSource,
            checkerboardPreview = PreviewImage.Parent is Grid previewHost
                                  && previewHost.Background is DrawingBrush,
            navigationStates = _qaNavigationStates,
            resultSourceImageCount = _lastResult?.SourceImageCount ?? 0,
            resultOutputPageCount = _lastResult?.OutputPageCount ?? 0,
            exportedPath = _qaExportResult?.OutputPath,
            exportedSourceImageCount = _qaExportResult?.SourceImageCount ?? 0,
            exportedOutputPageCount = _qaExportResult?.OutputPageCount ?? 0,
            rows = options.Rows,
            columns = options.Columns,
            paper = options.PaperSize.ToString(),
            orientation = options.Orientation.ToString(),
            options.MarginMillimeters,
            options.GutterMillimeters,
            options.AutoRotate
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

    private void ImageToPdfWindow_Closed(object? sender, EventArgs e)
    {
        DeleteDirectory(_tempRoot);
    }

    private static void DeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        var fullPath = Path.GetFullPath(path);
        var allowedRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "LgcViewer", "ImagePdf"));
        if (!fullPath.StartsWith(allowedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try { Directory.Delete(fullPath, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed record PreviewNavigationQaState(
        int Page,
        int PageCount,
        bool PreviousEnabled,
        bool NextEnabled,
        string Label);
}

public sealed class ImagePdfItem(string path, int order) : INotifyPropertyChanged
{
    private int _order = order;

    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileName(path);

    public int Order
    {
        get => _order;
        set
        {
            if (_order == value) return;
            _order = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Order)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
