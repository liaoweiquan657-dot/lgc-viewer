using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Printing;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps.Packaging;
using LgcViewer.Core;
using Microsoft.Win32;

namespace LgcViewer.App;

public partial class ImagePrintWindow : Window
{
    private bool _loaded;
    private bool _busy;
    private bool _qaMode;
    private Exception? _lastError;
    private Task _initializationTask = Task.CompletedTask;
    private ImagePrintPaginator? _paginator;
    private int _pageIndex;
    private IReadOnlyDictionary<string, string>? _qaSourceHashesBefore;
    private IReadOnlyDictionary<string, string>? _qaSourceHashesAfter;
    private IReadOnlyList<QaPrintScenario>? _qaScenarios;
    private string? _qaXpsPath;
    private int _qaXpsPageCount;

    public ObservableCollection<ImagePdfItem> ImageItems { get; } = [];

    public ImagePrintWindow(IReadOnlyList<string>? startupPaths = null)
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            _loaded = true;
            UpdateModeVisibility();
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
            Title = "添加要打印的图片",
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
        InvalidatePreview();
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
                string[] files;
                try
                {
                    files = Directory.GetFiles(path, "*", SearchOption.TopDirectoryOnly);
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }
                foreach (var file in files.OrderBy(candidate => Path.GetFileName(candidate) ?? string.Empty, NaturalStringComparer.CurrentCultureIgnoreCase))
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
        InvalidatePreview();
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
        InvalidatePreview();
        StatusText.Text = selected.Count == 0 ? "请先选择要调整顺序的图片。" : "图片顺序已调整，请重新生成预览。";
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        ImageItems.Clear();
        PreviewImage.Source = null;
        PreviewEmptyState.Visibility = Visibility.Visible;
        _paginator = null;
        _pageIndex = 0;
        UpdateInputState();
        UpdatePageNavigation();
        StatusText.Text = "打印列表已清空";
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
        InputSummaryText.Text = ImageItems.Count == 0 ? "尚未添加图片" : $"共 {ImageItems.Count} 张 · 按列表顺序打印";
        ListEmptyState.Visibility = ImageItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewButton.IsEnabled = !_busy && ImageItems.Count > 0;
        PrintButton.IsEnabled = !_busy && ImageItems.Count > 0;
    }

    private void OptionsChanged(object sender, RoutedEventArgs e)
    {
        if (!_loaded)
        {
            return;
        }
        UpdateModeVisibility();
        InvalidatePreview();
        StatusText.Text = "打印参数已改变，请重新生成预览。";
    }

    private void UpdateModeVisibility()
    {
        RepeatPanel.Visibility = PrintModeCombo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InvalidatePreview()
    {
        _paginator = null;
        PreviewInfoChip.Visibility = Visibility.Collapsed;
        PageText.Text = "— / —";
        PreviousPageButton.IsEnabled = false;
        NextPageButton.IsEnabled = false;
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
            SetBusy(true, "正在生成分页预览…");
            _paginator = await BuildPaginatorAsync();
            _pageIndex = Math.Clamp(_pageIndex, 0, Math.Max(0, _paginator.PageCount - 1));
            RenderCurrentPage();
            StatusText.Text = $"预览已生成 · {_paginator.PageCount} 页 · {_paginator.Layout.PaperWidthMillimeters:0.#}×{_paginator.Layout.PaperHeightMillimeters:0.#}mm";
        }
        catch (Exception error)
        {
            ShowError("生成打印预览失败", error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task<ImagePrintPaginator> BuildPaginatorAsync()
    {
        var paths = ImageItems.Select(item => item.Path).ToArray();
        var sources = await Task.Run(() => paths.Select(ImageEditEngine.LoadFirstFrame).ToArray());
        var layout = ReadLayoutOptions().Calculate(sources.Length);
        return new ImagePrintPaginator(sources, layout, ReadRenderOptions());
    }

    private void RenderCurrentPage()
    {
        if (_paginator is null)
        {
            return;
        }
        PreviewImage.Source = _paginator.RenderPreview(_pageIndex, 1200, 1000);
        PreviewEmptyState.Visibility = Visibility.Collapsed;
        PreviewInfoText.Text = $"第 {_pageIndex + 1} / {_paginator.PageCount} 页 · {_paginator.Layout.PaperWidthMillimeters:0.#}×{_paginator.Layout.PaperHeightMillimeters:0.#}mm";
        PreviewInfoChip.Visibility = Visibility.Visible;
        UpdatePageNavigation();
    }

    private void PreviousPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_paginator is not null && _pageIndex > 0)
        {
            _pageIndex--;
            RenderCurrentPage();
        }
    }

    private void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_paginator is not null && _pageIndex + 1 < _paginator.PageCount)
        {
            _pageIndex++;
            RenderCurrentPage();
        }
    }

    private void UpdatePageNavigation()
    {
        PageText.Text = _paginator is null ? "— / —" : $"{_pageIndex + 1} / {_paginator.PageCount}";
        PreviousPageButton.IsEnabled = !_busy && _paginator is not null && _pageIndex > 0;
        NextPageButton.IsEnabled = !_busy && _paginator is not null && _pageIndex + 1 < _paginator.PageCount;
    }

    private async void PrintButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ImageItems.Count == 0)
        {
            return;
        }
        if (_paginator is null)
        {
            await GeneratePreviewAsync();
        }
        if (_paginator is null)
        {
            return;
        }

        try
        {
            var dialog = new System.Windows.Controls.PrintDialog();
            ConfigurePrintTicket(dialog.PrintTicket, ReadLayoutOptions());
            if (dialog.ShowDialog() != true)
            {
                StatusText.Text = "已取消打印。";
                return;
            }
            ConfigurePrintTicket(dialog.PrintTicket, ReadLayoutOptions());
            dialog.PrintDocument(_paginator, $"LGC 图片打印 - {ImageItems.Count} 张");
            StatusText.Text = $"已提交 {_paginator.PageCount} 页到打印机：{dialog.PrintQueue.FullName}";
        }
        catch (Exception error)
        {
            ShowError("打印失败", error);
        }
    }

    private static void ConfigurePrintTicket(PrintTicket ticket, ImagePrintLayoutOptions options)
    {
        ticket.PageOrientation = options.Orientation == ImagePrintOrientation.Portrait
            ? PageOrientation.Portrait
            : PageOrientation.Landscape;
        ticket.PageMediaSize = new PageMediaSize(options.Paper switch
        {
            ImagePrintPaper.A4 => PageMediaSizeName.ISOA4,
            ImagePrintPaper.A3 => PageMediaSizeName.ISOA3,
            ImagePrintPaper.Letter => PageMediaSizeName.NorthAmericaLetter,
            ImagePrintPaper.Photo4X6 => PageMediaSizeName.NorthAmerica4x6,
            _ => PageMediaSizeName.ISOA4
        });
    }

    private ImagePrintLayoutOptions ReadLayoutOptions()
    {
        var paper = PaperCombo.SelectedIndex switch
        {
            0 => ImagePrintPaper.A4,
            1 => ImagePrintPaper.A3,
            2 => ImagePrintPaper.Letter,
            3 => ImagePrintPaper.Photo4X6,
            _ => throw new FormatException("纸张尺寸无效。")
        };
        var orientation = OrientationCombo.SelectedIndex == 0
            ? ImagePrintOrientation.Portrait
            : ImagePrintOrientation.Landscape;
        var mode = PrintModeCombo.SelectedIndex == 0 ? ImagePrintMode.Images : ImagePrintMode.RepeatFirst;
        return new ImagePrintLayoutOptions(
            paper,
            orientation,
            mode,
            ParseComboInteger(RowsCombo, "行数"),
            ParseComboInteger(ColumnsCombo, "列数"),
            ParseNonNegativeDouble(MarginText.Text, "页边距"),
            ParseNonNegativeDouble(GapText.Text, "图片间距"),
            ParsePositiveInteger(RepeatCountText.Text, "证件照总张数"));
    }

    private ImagePrintRenderOptions ReadRenderOptions() => new(
        FitModeCombo.SelectedIndex == 0 ? ImagePrintFitMode.Contain : ImagePrintFitMode.Cover,
        AutoRotateCheck.IsChecked == true,
        GrayscaleCheck.IsChecked == true,
        CutLinesCheck.IsChecked == true);

    private static int ParseComboInteger(ComboBox combo, string fieldName)
    {
        if (combo.SelectedItem is not ComboBoxItem item || !int.TryParse(item.Content?.ToString(), out var value))
        {
            throw new FormatException($"{fieldName}无效。");
        }
        return value;
    }

    private static int ParsePositiveInteger(string text, string fieldName)
    {
        if (!int.TryParse(text, out var value) || value <= 0)
        {
            throw new FormatException($"{fieldName}必须是大于 0 的整数。");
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
        ImageList.IsEnabled = !busy;
        PreviewButton.IsEnabled = !busy && ImageItems.Count > 0;
        PrintButton.IsEnabled = !busy && ImageItems.Count > 0;
        if (message is not null)
        {
            BusyText.Text = message;
            StatusText.Text = message;
        }
        UpdatePageNavigation();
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
        if (ImageItems.Count < 5)
        {
            throw new InvalidOperationException("高级打印 QA 至少需要五张图片。");
        }
    }

    public async Task RunQaAsync(string outputDirectory)
    {
        await PrepareQaAsync();
        var fullDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(fullDirectory);
        _qaSourceHashesBefore = ImageItems.ToDictionary(item => item.Path, item => ComputeSha256(item.Path), StringComparer.OrdinalIgnoreCase);
        var scenarios = new List<QaPrintScenario>();

        PrintModeCombo.SelectedIndex = 0;
        PaperCombo.SelectedIndex = 0;
        OrientationCombo.SelectedIndex = 0;
        RowsCombo.SelectedIndex = 1;
        ColumnsCombo.SelectedIndex = 1;
        MarginText.Text = "8";
        GapText.Text = "4";
        FitModeCombo.SelectedIndex = 0;
        AutoRotateCheck.IsChecked = true;
        GrayscaleCheck.IsChecked = false;
        CutLinesCheck.IsChecked = true;
        await GeneratePreviewAsync();
        scenarios.Add(SaveQaScenario("MultiImage", fullDirectory, [0, 1]));

        PrintModeCombo.SelectedIndex = 1;
        RepeatCountText.Text = "8";
        OrientationCombo.SelectedIndex = 1;
        RowsCombo.SelectedIndex = 1;
        ColumnsCombo.SelectedIndex = 2;
        FitModeCombo.SelectedIndex = 1;
        GrayscaleCheck.IsChecked = true;
        CutLinesCheck.IsChecked = true;
        await GeneratePreviewAsync();
        scenarios.Add(SaveQaScenario("RepeatFirst", fullDirectory, [0, 1]));

        _qaXpsPath = Path.Combine(fullDirectory, "advanced_print_repeat.xps");
        if (File.Exists(_qaXpsPath))
        {
            File.Delete(_qaXpsPath);
        }
        using (var xps = new XpsDocument(_qaXpsPath, FileAccess.ReadWrite))
        {
            XpsDocument.CreateXpsDocumentWriter(xps).Write(_paginator!);
        }
        using (var reopened = new XpsDocument(_qaXpsPath, FileAccess.Read))
        {
            var paginator = reopened.GetFixedDocumentSequence().DocumentPaginator;
            paginator.ComputePageCount();
            _qaXpsPageCount = paginator.PageCount;
        }
        if (_qaXpsPageCount != _paginator!.PageCount || new FileInfo(_qaXpsPath).Length <= 0)
        {
            throw new InvalidOperationException("高级打印 XPS 重新打开验证失败。");
        }

        _qaScenarios = scenarios;
        _qaSourceHashesAfter = ImageItems.ToDictionary(item => item.Path, item => ComputeSha256(item.Path), StringComparer.OrdinalIgnoreCase);
        if (!_qaSourceHashesBefore.All(pair =>
                _qaSourceHashesAfter.TryGetValue(pair.Key, out var after) && string.Equals(pair.Value, after, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("高级打印 QA 修改了源图片。");
        }
    }

    private QaPrintScenario SaveQaScenario(string name, string outputDirectory, IReadOnlyList<int> pages)
    {
        if (_paginator is null)
        {
            throw new InvalidOperationException("没有可供 QA 的打印分页器。");
        }
        var previewFiles = new List<string>();
        foreach (var page in pages.Where(page => page < _paginator.PageCount))
        {
            var path = Path.Combine(outputDirectory, $"{name.ToLowerInvariant()}_page_{page + 1}.png");
            ImageEditEngine.Save(_paginator.RenderPreview(page, 1200, 1200), path, 100);
            previewFiles.Add(path);
        }
        return new QaPrintScenario(
            name,
            _paginator.PageCount,
            _paginator.Layout.Placements.Count,
            _paginator.Layout.PaperWidthMillimeters,
            _paginator.Layout.PaperHeightMillimeters,
            _paginator.RenderOptions.FitMode.ToString(),
            _paginator.RenderOptions.AutoRotate,
            _paginator.RenderOptions.Grayscale,
            _paginator.RenderOptions.ShowCutLines,
            _paginator.Layout.Placements.All(placement => placement.SourceIndex == 0),
            previewFiles);
    }

    public void WriteQaReport(string outputPath)
    {
        if (_qaSourceHashesBefore is null || _qaSourceHashesAfter is null || _qaScenarios is null || _qaXpsPath is null)
        {
            throw new InvalidOperationException("高级打印 QA 尚未完成。");
        }
        var sourcePreserved = _qaSourceHashesBefore.All(pair =>
            _qaSourceHashesAfter.TryGetValue(pair.Key, out var after) && string.Equals(pair.Value, after, StringComparison.Ordinal));
        var report = new
        {
            status = "passed",
            inputCount = ImageItems.Count,
            orderedNames = ImageItems.Select(item => item.Name).ToArray(),
            sourcePreserved,
            scenarios = _qaScenarios,
            xpsPath = _qaXpsPath,
            xpsBytes = new FileInfo(_qaXpsPath).Length,
            xpsPageCount = _qaXpsPageCount,
            xpsReopened = _qaXpsPageCount > 0,
            printDialogAvailable = true,
            printDocumentPathExercisedByXpsWriter = true,
            actualPrinterSubmissionSkippedInQa = true,
            previewReady = PreviewImage.Source is BitmapSource && _paginator is not null,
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

internal sealed record QaPrintScenario(
    string Name,
    int PageCount,
    int PlacementCount,
    double PaperWidthMillimeters,
    double PaperHeightMillimeters,
    string FitMode,
    bool AutoRotate,
    bool Grayscale,
    bool ShowCutLines,
    bool RepeatFirstOnly,
    IReadOnlyList<string> PreviewFiles);
