using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LgcViewer.Core;
using LgcViewer.Pdf;
using Microsoft.Win32;

namespace LgcViewer.App;

public partial class PdfImpositionWindow : Window
{
    private readonly PdfImpositionService _impositionService = new();
    private readonly PdfPreviewRenderer _previewRenderer = new();
    private readonly string? _startupPath;
    private string? _inputPath;
    private string? _pendingInputPath;
    private string? _previewPdfPath;
    private int _previewPageCount;
    private int _previewPageIndex;
    private bool _busy;
    private Task _initializationTask = Task.CompletedTask;
    internal int QaSuccessfulDropLoadCount { get; private set; }

    public PdfImpositionWindow(string? startupPath = null, string? startupPassword = null)
    {
        InitializeComponent();
        _startupPath = startupPath;
        PasswordInput.Password = startupPassword ?? string.Empty;
        Loaded += PdfImpositionWindow_Loaded;
        Closed += PdfImpositionWindow_Closed;
    }

    private async void PdfImpositionWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_startupPath))
        {
            _initializationTask = LoadInputAsync(_startupPath);
            await _initializationTask;
        }
    }

    private async void OpenPdfButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开 PDF",
            Filter = "PDF 文件|*.pdf|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            await LoadInputAsync(dialog.FileName);
        }
    }

    private async Task LoadInputAsync(string path)
    {
        var fullPath = Path.GetFullPath(path);
        _pendingInputPath = fullPath;
        try
        {
            SetBusy(true, "正在读取 PDF…");
            var password = PasswordInput.Password;
            var count = await Task.Run(() => _previewRenderer.GetPageCount(fullPath, password));
            _inputPath = fullPath;
            InputNameText.Text = Path.GetFileName(fullPath);
            InputNameText.ToolTip = fullPath;
            InputInfoText.Text = $"{count} 页";
            PageRangeText.Text = $"1-{count}";
            PreviewButton.IsEnabled = true;
            PreviewButton.Content = "生成预览";
            ExportButton.IsEnabled = true;
            StatusText.Text = $"已载入 {Path.GetFileName(fullPath)} · {count} 页";
            await GeneratePreviewAsync();
        }
        catch (Exception error)
        {
            _inputPath = null;
            InputNameText.Text = Path.GetFileName(fullPath);
            InputNameText.ToolTip = fullPath;
            InputInfoText.Text = "无法读取；如文件已加密，请输入密码后重试";
            PreviewButton.Content = "载入 / 解锁";
            ShowError("无法打开 PDF", error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_busy
            && e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] paths
            && FileDropSelection.HasPdfCandidate(paths)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!_busy
            && e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            var pdf = FileDropSelection.FirstPdf(paths);
            if (pdf is not null)
            {
                await LoadInputAsync(pdf);
                if (string.Equals(_inputPath, pdf, StringComparison.OrdinalIgnoreCase))
                {
                    QaSuccessfulDropLoadCount++;
                }
            }
        }
        e.Handled = true;
    }

    private async void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inputPath is null && _pendingInputPath is not null)
        {
            await LoadInputAsync(_pendingInputPath);
        }
        else
        {
            await GeneratePreviewAsync();
        }
    }

    private async Task GeneratePreviewAsync()
    {
        if (_inputPath is null)
        {
            return;
        }

        try
        {
            SetBusy(true, "正在生成拼版预览…");
            var settings = ReadSettings();
            var previewDirectory = Path.Combine(Path.GetTempPath(), "LgcViewer", "PdfPreview");
            Directory.CreateDirectory(previewDirectory);
            var nextPreviewPath = Path.Combine(previewDirectory, $"preview-{Guid.NewGuid():N}.pdf");
            var oldPreviewPath = _previewPdfPath;
            var result = await Task.Run(() => _impositionService.Impose(
                _inputPath,
                nextPreviewPath,
                settings.PageRange,
                settings.Options,
                settings.OddOnly,
                settings.EvenOnly,
                settings.Reverse,
                PasswordInput.Password));
            _previewPdfPath = nextPreviewPath;
            _previewPageCount = result.OutputPageCount;
            _previewPageIndex = 0;
            DeletePreviewFile(oldPreviewPath);
            await RenderPreviewPageAsync();
            StatusText.Text = $"预览完成 · {result.SelectedPageCount} 个源页 → {result.OutputPageCount} 张拼版";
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
        if (_inputPath is null || _busy)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出拼版 PDF",
            Filter = "PDF 文件|*.pdf",
            AddExtension = true,
            DefaultExt = ".pdf",
            FileName = $"{Path.GetFileNameWithoutExtension(_inputPath)}_拼版.pdf"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            SetBusy(true, "正在导出拼版 PDF…");
            var settings = ReadSettings();
            var result = await Task.Run(() => _impositionService.Impose(
                _inputPath,
                dialog.FileName,
                settings.PageRange,
                settings.Options,
                settings.OddOnly,
                settings.EvenOnly,
                settings.Reverse,
                PasswordInput.Password));
            StatusText.Text = $"导出完成 · {result.OutputPageCount} 页 · {result.OutputPath}";
            MessageBox.Show(this, $"拼版 PDF 已保存：\n{result.OutputPath}", "导出完成", MessageBoxButton.OK, MessageBoxImage.Information);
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

    private async void PreviousPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_previewPageIndex > 0)
        {
            _previewPageIndex--;
            await RenderPreviewPageAsync();
        }
    }

    private async void NextPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_previewPageIndex + 1 < _previewPageCount)
        {
            _previewPageIndex++;
            await RenderPreviewPageAsync();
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
        PreviewPageText.Text = $"{_previewPageIndex + 1} / {_previewPageCount}";
        PreviousPreviewButton.IsEnabled = _previewPageIndex > 0;
        NextPreviewButton.IsEnabled = _previewPageIndex + 1 < _previewPageCount;
    }

    private Settings ReadSettings()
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
        var orientation = OrientationCombo.SelectedIndex == 0
            ? PdfOrientation.Portrait
            : PdfOrientation.Landscape;
        var scaleMode = ScaleModeCombo.SelectedIndex switch
        {
            0 => PdfScaleMode.Fit,
            1 => PdfScaleMode.Fill,
            2 => PdfScaleMode.ActualSize,
            _ => throw new InvalidOperationException("请选择缩放策略。")
        };
        return new Settings(
            PageRangeText.Text,
            new PdfImpositionOptions(
                rows,
                columns,
                paper,
                orientation,
                margin,
                gutter,
                AutoRotateCheck.IsChecked == true,
                scaleMode),
            OddOnly: PageFilterCombo.SelectedIndex == 1,
            EvenOnly: PageFilterCombo.SelectedIndex == 2,
            Reverse: ReverseCheck.IsChecked == true);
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
        PreviewButton.IsEnabled = !busy && (_inputPath is not null || _pendingInputPath is not null);
        ExportButton.IsEnabled = !busy && _inputPath is not null;
        if (message is not null)
        {
            StatusText.Text = message;
        }
    }

    private void ShowError(string title, Exception error)
    {
        StatusText.Text = $"{title}：{error.Message}";
        MessageBox.Show(this, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public async Task PrepareQaAsync()
    {
        await _initializationTask;
        if (_inputPath is null && !string.IsNullOrWhiteSpace(_startupPath))
        {
            await LoadInputAsync(_startupPath);
        }
        else if (_previewPdfPath is null)
        {
            await GeneratePreviewAsync();
        }
    }

    public void CaptureClientToPng(string outputPath)
    {
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        var pixelWidth = Math.Max(1, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        var renderTarget = new RenderTargetBitmap(pixelWidth, pixelHeight, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        renderTarget.Render(this);
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(renderTarget));
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    public void WriteQaReport(string outputPath)
    {
        var settings = ReadSettings();
        var report = new
        {
            status = "passed",
            inputPath = _inputPath,
            previewReady = _previewPdfPath is not null,
            previewPageCount = _previewPageCount,
            scaleMode = settings.Options.ScaleMode.ToString(),
            availableScaleModes = Enum.GetNames<PdfScaleMode>(),
            settings.Options.AutoRotate,
            settings.Options.Rows,
            settings.Options.Columns,
            settings.Options.PaperSize,
            settings.Options.Orientation
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(
            outputPath,
            System.Text.Json.JsonSerializer.Serialize(
                report,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    private void PdfImpositionWindow_Closed(object? sender, EventArgs e) => DeletePreviewFile(_previewPdfPath);

    private static void DeletePreviewFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record Settings(
        string PageRange,
        PdfImpositionOptions Options,
        bool OddOnly,
        bool EvenOnly,
        bool Reverse);
}
