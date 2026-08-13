using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LgcViewer.Core;
using Microsoft.Win32;

namespace LgcViewer.App;

public partial class LocalOcrWindow : Window
{
    private readonly IReadOnlyList<string> _startupPaths;
    private readonly LocalOcrService _service = new();
    private readonly ObservableCollection<OcrPageViewItem> _resultPages = [];
    private readonly ScreenshotHotkeyService _screenshotHotkeyService;
    private CancellationTokenSource? _cancellation;
    private LocalOcrDocumentResult? _document;
    private OcrPageViewItem? _selectedPage;
    private string? _qaPendingPdfPath;
    private bool _busy;
    private bool _qaMode;
    private bool _captureInProgress;
    private bool _updatingScreenshotHotkeyControls;
    private bool _suppressResultTextChanged;
    private Task _initializationTask = Task.CompletedTask;
    private IReadOnlyDictionary<string, string>? _qaSourceHashesBefore;
    private IReadOnlyDictionary<string, string>? _qaSourceHashesAfter;
    private List<QaOcrScenario>? _qaScenarios;
    private List<QaOcrOutput>? _qaOutputs;

    public ObservableCollection<OcrSourceItem> SourceItems { get; } = [];

    public LocalOcrWindow(IReadOnlyList<string>? startupPaths = null)
    {
        _startupPaths = startupPaths ?? [];
        _screenshotHotkeyService = ((App)Application.Current).ScreenshotHotkeyService;
        InitializeComponent();
        ResultPageCombo.ItemsSource = _resultPages;
        UpdateScreenshotHotkeyControls();
        _screenshotHotkeyService.StateChanged += ScreenshotHotkeyService_StateChanged;
        Loaded += async (_, _) =>
        {
            _initializationTask = InitializeAsync();
            await _initializationTask;
        };
        Closed += (_, _) =>
        {
            _cancellation?.Cancel();
            _document?.Dispose();
            _screenshotHotkeyService.StateChanged -= ScreenshotHotkeyService_StateChanged;
        };
    }

    public void EnableQaMode() => _qaMode = true;

    private Task InitializeAsync()
    {
        _service.ValidateRuntime();
        if (_qaMode)
        {
            _qaPendingPdfPath = _startupPaths.FirstOrDefault(IsPdf);
            AddSources(_startupPaths.Where(path => !IsPdf(path)));
        }
        else
        {
            AddSources(_startupPaths);
        }

        StatusText.Text = _screenshotHotkeyService.WarningMessage ?? "本地中英文模型已就绪";
        return Task.CompletedTask;
    }

    private void ScreenshotHotkeyService_StateChanged() => UpdateScreenshotHotkeyControls();

    private void ScreenshotHotkeyEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingScreenshotHotkeyControls)
        {
            return;
        }

        var enabled = ScreenshotHotkeyEnabledCheckBox.IsChecked == true;
        try
        {
            if (!_screenshotHotkeyService.TrySetEnabled(enabled, out var errorMessage))
            {
                UpdateScreenshotHotkeyControls();
                ShowHotkeyConflictMessage(errorMessage!);
                return;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowHotkeySettingsSaveError(error);
        }

        UpdateScreenshotHotkeyControls();
        StatusText.Text = enabled
            ? $"截图快捷键已启用：{_screenshotHotkeyService.Preferences.Gesture.ToDisplayString()}（LGC 运行期间全局生效）"
            : "截图快捷键已关闭";
    }

    private void ScreenshotHotkeyTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key
        };
        if (key == Key.Escape)
        {
            Keyboard.ClearFocus();
            return;
        }

        var modifiers = ToGlobalHotkeyModifiers(Keyboard.Modifiers);
        var gesture = new ScreenshotHotkeyGesture(modifiers, KeyInterop.VirtualKeyFromKey(key));
        if (!gesture.IsValid)
        {
            StatusText.Text = "快捷键必须包含 Ctrl、Alt、Shift 或 Win，并再按一个非修饰键";
            return;
        }

        try
        {
            if (!_screenshotHotkeyService.TrySetGesture(gesture, out var errorMessage))
            {
                UpdateScreenshotHotkeyControls();
                ShowHotkeyConflictMessage(errorMessage!);
                Keyboard.ClearFocus();
                return;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowHotkeySettingsSaveError(error);
        }

        UpdateScreenshotHotkeyControls();
        StatusText.Text = $"截图快捷键已设置为 {gesture.ToDisplayString()}。如与其他软件内部快捷键冲突，请更换组合键";
        Keyboard.ClearFocus();
    }

    private void UpdateScreenshotHotkeyControls()
    {
        _updatingScreenshotHotkeyControls = true;
        try
        {
            ScreenshotHotkeyEnabledCheckBox.IsChecked = _screenshotHotkeyService.Preferences.Enabled;
            ScreenshotHotkeyTextBox.Text = _screenshotHotkeyService.Preferences.Gesture.ToDisplayString();
            var warning = _screenshotHotkeyService.WarningMessage;
            ScreenshotHotkeyConflictIndicator.Visibility = warning is null
                ? Visibility.Collapsed
                : Visibility.Visible;
            ScreenshotHotkeyConflictIndicator.ToolTip = warning;
        }
        finally
        {
            _updatingScreenshotHotkeyControls = false;
        }
    }

    private void ShowHotkeySettingsSaveError(Exception error)
    {
        var message = $"快捷键当前已生效，但设置无法保存：{error.Message}";
        StatusText.Text = message;
        MessageBox.Show(this, message, "快捷键设置", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ShowHotkeyConflictMessage(string message) =>
        MessageBox.Show(
            this,
            message + "\n\nWindows 只能检测已注册的全局热键；其他软件内部使用的普通快捷键无法提前识别。如实际使用时冲突，请更换组合键。",
            "截图快捷键冲突",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

    private static GlobalHotkeyModifiers ToGlobalHotkeyModifiers(ModifierKeys modifiers)
    {
        var result = GlobalHotkeyModifiers.None;
        if (modifiers.HasFlag(ModifierKeys.Control)) result |= GlobalHotkeyModifiers.Control;
        if (modifiers.HasFlag(ModifierKeys.Alt)) result |= GlobalHotkeyModifiers.Alt;
        if (modifiers.HasFlag(ModifierKeys.Shift)) result |= GlobalHotkeyModifiers.Shift;
        if (modifiers.HasFlag(ModifierKeys.Windows)) result |= GlobalHotkeyModifiers.Windows;
        return result;
    }

    private void AddFilesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "添加要识别的图片或 PDF",
            Filter = $"图片与 PDF|{ImageFileCatalog.OpenDialogPattern};*.pdf|图片|{ImageFileCatalog.OpenDialogPattern}|PDF|*.pdf|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            AddSources(dialog.FileNames);
        }
    }

    private async void CaptureScreenButton_Click(object sender, RoutedEventArgs e) =>
        await StartScreenshotRecognitionAsync();

    public async Task StartScreenshotRecognitionFromHotkeyAsync()
    {
        await _initializationTask;
        await StartScreenshotRecognitionAsync();
    }

    private async Task StartScreenshotRecognitionAsync()
    {
        if (_busy || _captureInProgress)
        {
            return;
        }

        _captureInProgress = true;
        try
        {
            StatusText.Text = "请选择要识别的屏幕区域";
            Hide();
            await Task.Delay(180);
            var selector = new ScreenshotSelectionWindow(DesktopCaptureService.CaptureVirtualDesktop());
            var accepted = selector.ShowDialog() == true;
            Show();
            Activate();
            if (!accepted || selector.SelectedBitmap is null)
            {
                StatusText.Text = "已取消截图识字";
                return;
            }

            var captureDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LgcViewer",
                "Captures");
            Directory.CreateDirectory(captureDirectory);
            var capturePath = Path.Combine(captureDirectory, $"截图_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
            ImageEditEngine.Save(selector.SelectedBitmap, capturePath, 100);
            SourceItems.Clear();
            AddSources([capturePath]);
            StatusText.Text = "截图已保存到本机，正在识别…";
            await RunRecognitionAsync(showErrors: true);
        }
        catch (Exception error)
        {
            if (!IsVisible)
            {
                Show();
            }
            Activate();
            StatusText.Text = $"截图识字失败：{error.Message}";
            MessageBox.Show(this, error.Message, "截图识字失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _captureInProgress = false;
        }
    }

    private void AddSources(IEnumerable<string> candidates)
    {
        var valid = ExpandPaths(candidates)
            .Where(File.Exists)
            .Select(Path.GetFullPath)
            .Where(path => IsPdf(path) || ImageFileCatalog.IsSupported(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (valid.Length == 0)
        {
            return;
        }

        var incomingPdf = valid.FirstOrDefault(IsPdf);
        var existingPdf = SourceItems.Any(item => item.IsPdf);
        var skipped = 0;
        if (incomingPdf is not null)
        {
            if (SourceItems.Count > 0)
            {
                SourceItems.Clear();
            }

            SourceItems.Add(new OcrSourceItem(incomingPdf));
            skipped = valid.Length - 1;
        }
        else if (existingPdf)
        {
            skipped = valid.Length;
        }
        else
        {
            var existing = SourceItems.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in valid)
            {
                if (existing.Add(path))
                {
                    SourceItems.Add(new OcrSourceItem(path));
                }
                else
                {
                    skipped++;
                }
            }
        }

        ClearResults();
        UpdateInputState();
        StatusText.Text = skipped > 0
            ? $"已添加 {SourceItems.Count} 个来源，跳过 {skipped} 个冲突或重复文件"
            : $"已添加 {SourceItems.Count} 个识别来源";
    }

    private static IEnumerable<string> ExpandPaths(IEnumerable<string> paths)
    {
        foreach (var candidate in paths.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            if (File.Exists(candidate))
            {
                yield return candidate;
            }
            else if (Directory.Exists(candidate))
            {
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(candidate, "*", SearchOption.TopDirectoryOnly)
                        .OrderBy(path => Path.GetFileName(path) ?? string.Empty, NaturalStringComparer.CurrentCultureIgnoreCase)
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
        if (_busy)
        {
            return;
        }

        var selected = SourceList.SelectedItems.Cast<OcrSourceItem>().ToArray();
        foreach (var item in selected)
        {
            SourceItems.Remove(item);
        }

        ClearResults();
        UpdateInputState();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        SourceItems.Clear();
        ClearResults();
        UpdateInputState();
        StatusText.Text = "已清空识别来源";
    }

    private async void RecognizeButton_Click(object sender, RoutedEventArgs e) => await RunRecognitionAsync(showErrors: true);

    private async Task<LocalOcrDocumentResult?> RunRecognitionAsync(bool showErrors)
    {
        if (_busy || SourceItems.Count == 0)
        {
            return null;
        }

        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        SetBusy(true, "正在准备本地 OCR…");
        try
        {
            var progress = new Progress<LocalOcrProgress>(UpdateProgress);
            var options = new LocalOcrOptions(
                (LocalOcrLanguage)Math.Clamp(LanguageCombo.SelectedIndex, 0, 2),
                PageRangeText.Text,
                string.IsNullOrEmpty(PdfPasswordBox.Password) ? null : PdfPasswordBox.Password,
                EnhanceCheck.IsChecked == true);
            var result = await _service.RecognizeAsync(
                SourceItems.Select(item => item.Path).ToArray(),
                options,
                progress,
                _cancellation.Token);
            ApplyDocument(result);
            StatusText.Text = $"识别完成：{result.Pages.Count} 页，{result.VisibleCharacterCount} 个非空白字符，检出 {result.TotalTableCount} 个表格，平均置信度 {result.MeanConfidence * 100:0.0}%";
            return result;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "识别已取消，源文件未修改";
            return null;
        }
        catch (Exception error)
        {
            StatusText.Text = $"识别失败：{error.Message}";
            if (showErrors)
            {
                MessageBox.Show(this, error.Message, "本地 OCR", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            return null;
        }
        finally
        {
            SetBusy(false, string.Empty);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => _cancellation?.Cancel();

    private void UpdateProgress(LocalOcrProgress progress)
    {
        BusyText.Text = progress.Message;
        if (progress.Total <= 0)
        {
            BusyProgress.IsIndeterminate = true;
            return;
        }

        BusyProgress.IsIndeterminate = false;
        BusyProgress.Maximum = progress.Total;
        BusyProgress.Value = progress.Completed;
    }

    private void ApplyDocument(LocalOcrDocumentResult result)
    {
        _document?.Dispose();
        _document = result;
        _resultPages.Clear();
        foreach (var page in result.Pages)
        {
            _resultPages.Add(new OcrPageViewItem(page));
        }

        ResultPageCombo.IsEnabled = _resultPages.Count > 0;
        ResultPageCombo.SelectedIndex = _resultPages.Count > 0 ? 0 : -1;
        UpdateResultActions();
    }

    private void ResultPageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedPage = ResultPageCombo.SelectedItem as OcrPageViewItem;
        _suppressResultTextChanged = true;
        ResultTextBox.Text = _selectedPage?.Text ?? string.Empty;
        _suppressResultTextChanged = false;
        ShowSelectedPage();
    }

    private void ResultTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressResultTextChanged && _selectedPage is not null)
        {
            _selectedPage.Text = ResultTextBox.Text;
        }
    }

    private void ShowSelectedPage()
    {
        if (_selectedPage is null)
        {
            PreviewImage.Source = null;
            PreviewEmptyState.Visibility = Visibility.Visible;
            PreviewChip.Visibility = Visibility.Collapsed;
            PagePositionText.Text = "— / —";
            PreviousPageButton.IsEnabled = false;
            NextPageButton.IsEnabled = false;
            ResultSummaryText.Text = "尚未识别";
            return;
        }

        PreviewImage.Source = LoadBitmap(_selectedPage.PreviewPath);
        PreviewEmptyState.Visibility = Visibility.Collapsed;
        PreviewChip.Visibility = Visibility.Visible;
        PreviewChipText.Text = $"{_selectedPage.PixelWidth}×{_selectedPage.PixelHeight} · 置信度 {_selectedPage.MeanConfidence * 100:0.0}%";
        var index = ResultPageCombo.SelectedIndex;
        PagePositionText.Text = $"{index + 1} / {_resultPages.Count}";
        PreviousPageButton.IsEnabled = index > 0;
        NextPageButton.IsEnabled = index + 1 < _resultPages.Count;
        ResultSummaryText.Text = $"{_selectedPage.DisplayName} · {_selectedPage.VisibleCharacterCount} 个非空白字符 · {_selectedPage.Tables.Count} 个表格";
    }

    private void PreviousPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (ResultPageCombo.SelectedIndex > 0)
        {
            ResultPageCombo.SelectedIndex--;
        }
    }

    private void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (ResultPageCombo.SelectedIndex + 1 < _resultPages.Count)
        {
            ResultPageCombo.SelectedIndex++;
        }
    }

    private void CopyCurrentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPage is not null)
        {
            Clipboard.SetText(_selectedPage.Text);
            StatusText.Text = "已复制当前页识别文字";
        }
    }

    private void CopyAllButton_Click(object sender, RoutedEventArgs e)
    {
        var text = ComposeEditedPlainText();
        if (!string.IsNullOrWhiteSpace(text))
        {
            Clipboard.SetText(text);
            StatusText.Text = "已复制全部识别文字";
        }
    }

    private void SaveTextButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存 OCR 文字",
            Filter = "UTF-8 文本|*.txt",
            DefaultExt = ".txt",
            AddExtension = true,
            FileName = SuggestedOutputName("_OCR.txt")
        };
        if (dialog.ShowDialog(this) == true)
        {
            SaveText(dialog.FileName);
        }
    }

    private void SaveTsvButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存 OCR TSV 坐标数据",
            Filter = "TSV 表格|*.tsv",
            DefaultExt = ".tsv",
            AddExtension = true,
            FileName = SuggestedOutputName("_OCR.tsv")
        };
        if (dialog.ShowDialog(this) == true)
        {
            SaveTsv(dialog.FileName);
        }
    }

    private void SaveWordButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出 OCR Word 文档",
            Filter = "Word 文档|*.docx",
            DefaultExt = ".docx",
            AddExtension = true,
            FileName = SuggestedOutputName("_OCR.docx")
        };
        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                SaveWord(dialog.FileName);
            }
            catch (Exception error)
            {
                StatusText.Text = $"Word 导出失败：{error.Message}";
                MessageBox.Show(this, error.Message, "OCR Word 导出", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void SaveExcelButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出 OCR Excel 工作簿",
            Filter = "Excel 工作簿|*.xlsx",
            DefaultExt = ".xlsx",
            AddExtension = true,
            FileName = SuggestedOutputName("_OCR.xlsx")
        };
        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                SaveExcel(dialog.FileName);
            }
            catch (Exception error)
            {
                StatusText.Text = $"Excel 导出失败：{error.Message}";
                MessageBox.Show(this, error.Message, "OCR Excel 导出", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private async void SearchablePdfButton_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || _busy)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出可搜索 PDF",
            Filter = "PDF 文档|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            FileName = SuggestedOutputName("_可搜索.pdf")
        };
        if (dialog.ShowDialog(this) == true)
        {
            await ExportSearchablePdfAsync(dialog.FileName, showErrors: true);
        }
    }

    private async Task<bool> ExportSearchablePdfAsync(string outputPath, bool showErrors)
    {
        if (_document is null)
        {
            return false;
        }

        _cancellation?.Dispose();
        _cancellation = new CancellationTokenSource();
        SetBusy(true, "正在生成可搜索 PDF…");
        try
        {
            await _service.ExportSearchablePdfAsync(
                _document,
                outputPath,
                new Progress<LocalOcrProgress>(UpdateProgress),
                _cancellation.Token);
            StatusText.Text = $"可搜索 PDF 已保存：{outputPath}";
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "可搜索 PDF 导出已取消";
            return false;
        }
        catch (Exception error)
        {
            StatusText.Text = $"导出失败：{error.Message}";
            if (showErrors)
            {
                MessageBox.Show(this, error.Message, "可搜索 PDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            return false;
        }
        finally
        {
            SetBusy(false, string.Empty);
        }
    }

    private void SaveText(string outputPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        File.WriteAllText(outputPath, ComposeEditedPlainText(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        StatusText.Text = $"TXT 已保存：{outputPath}";
    }

    private void SaveTsv(string outputPath)
    {
        var builder = new StringBuilder();
        foreach (var page in _resultPages)
        {
            if (builder.Length > 0)
            {
                builder.AppendLine();
            }

            builder.Append("# ").AppendLine(page.DisplayName);
            builder.Append(page.TsvText.Trim());
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        File.WriteAllText(outputPath, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        StatusText.Text = $"TSV 已保存：{outputPath}";
    }

    private void SaveWord(string outputPath)
    {
        OcrOfficeExporter.ExportWord(CreateStructuredDocument(), outputPath);
        StatusText.Text = $"Word 已保存：{outputPath}";
    }

    private void SaveExcel(string outputPath)
    {
        OcrOfficeExporter.ExportExcel(CreateStructuredDocument(), outputPath);
        StatusText.Text = $"Excel 已保存：{outputPath}";
    }

    private OcrStructuredDocument CreateStructuredDocument() => new(
        _resultPages.Select(page => new OcrStructuredPage(
            page.SourceName,
            page.SourcePageNumber,
            page.Text,
            page.PixelWidth,
            page.PixelHeight,
            page.MeanConfidence,
            page.Tables)).ToArray());

    private string ComposeEditedPlainText() => OcrTextDocument.ComposePlainText(
        _resultPages.Select(page => new OcrTextPage(page.SourceName, page.SourcePageNumber, page.Text)).ToArray(),
        includeHeaders: _resultPages.Count > 1);

    private string SuggestedOutputName(string suffix)
    {
        var stem = SourceItems.Count == 1
            ? Path.GetFileNameWithoutExtension(SourceItems[0].Name)
            : "批量图片";
        return stem + suffix;
    }

    private void ClearResults()
    {
        _document?.Dispose();
        _document = null;
        _resultPages.Clear();
        _selectedPage = null;
        ResultPageCombo.SelectedIndex = -1;
        ResultPageCombo.IsEnabled = false;
        _suppressResultTextChanged = true;
        ResultTextBox.Clear();
        _suppressResultTextChanged = false;
        ShowSelectedPage();
        UpdateResultActions();
    }

    private void UpdateInputState()
    {
        var hasInput = SourceItems.Count > 0;
        var pdf = SourceItems.Count == 1 && SourceItems[0].IsPdf;
        SourceEmptyState.Visibility = hasInput ? Visibility.Collapsed : Visibility.Visible;
        SourceSummaryText.Text = hasInput
            ? pdf ? "1 个 PDF 文档" : $"{SourceItems.Count} 张图片"
            : "尚未添加文件";
        PageRangeText.IsEnabled = pdf && !_busy;
        PdfPasswordBox.IsEnabled = pdf && !_busy;
        RecognizeButton.IsEnabled = hasInput && !_busy;
    }

    private void UpdateResultActions()
    {
        var hasResult = _resultPages.Count > 0;
        ResultTextBox.IsEnabled = hasResult && !_busy;
        CopyCurrentButton.IsEnabled = hasResult && !_busy;
        CopyAllButton.IsEnabled = hasResult && !_busy;
        SaveTextButton.IsEnabled = hasResult && !_busy;
        SaveTsvButton.IsEnabled = hasResult && !_busy;
        SaveWordButton.IsEnabled = hasResult && !_busy;
        SaveExcelButton.IsEnabled = hasResult && !_busy;
        SearchablePdfButton.IsEnabled = hasResult && !_busy;
    }

    private void SetBusy(bool busy, string message)
    {
        _busy = busy;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BusyText.Text = message;
        BusyProgress.IsIndeterminate = busy;
        CancelButton.IsEnabled = busy;
        LanguageCombo.IsEnabled = !busy;
        EnhanceCheck.IsEnabled = !busy;
        SourceList.IsEnabled = !busy;
        UpdateInputState();
        UpdateResultActions();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_busy
            && e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] paths
            && FileDropSelection.HasOpenableCandidate(paths)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!_busy && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            AddSources(paths);
        }
    }

    private static BitmapSource LoadBitmap(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var bitmap = decoder.Frames[0];
        if (bitmap.CanFreeze)
        {
            bitmap.Freeze();
        }

        return bitmap;
    }

    private static bool IsPdf(string path) =>
        string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    public async Task PrepareQaAsync() => await _initializationTask;

    public async Task RunQaAsync(string exportDirectory)
    {
        if (!_qaMode)
        {
            throw new InvalidOperationException("OCR QA mode is not enabled.");
        }

        Directory.CreateDirectory(exportDirectory);
        var allSources = SourceItems.Select(item => item.Path)
            .Concat(_qaPendingPdfPath is null ? [] : [_qaPendingPdfPath])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _qaSourceHashesBefore = allSources.ToDictionary(path => path, ComputeSha256, StringComparer.OrdinalIgnoreCase);
        _qaScenarios = [];
        _qaOutputs = [];
        LanguageCombo.SelectedIndex = 0;
        EnhanceCheck.IsChecked = true;

        if (SourceItems.Count < 4)
        {
            throw new InvalidOperationException("OCR QA requires two text images, one table image, and one colored screenshot image.");
        }

        var imageDocument = await RunRecognitionAsync(showErrors: false)
            ?? throw new InvalidOperationException("Image OCR QA did not produce a result.");
        ValidateQaText(imageDocument,
        [
            "本地",
            "LGC-2026-0801",
            "OFFLINE OCR",
            "今日待办",
            "下楼扔垃圾",
            "喝水",
            "去公园遛狗",
            "去看周杰伦演唱会",
            "去看蔡依林演唱会"
        ]);
        var imageTextPath = Path.Combine(exportDirectory, "images_ocr.txt");
        var imageTsvPath = Path.Combine(exportDirectory, "images_ocr.tsv");
        var imagePdfPath = Path.Combine(exportDirectory, "images_searchable.pdf");
        var imageWordPath = Path.Combine(exportDirectory, "images_ocr.docx");
        var imageExcelPath = Path.Combine(exportDirectory, "images_ocr.xlsx");
        SaveText(imageTextPath);
        SaveTsv(imageTsvPath);
        ValidateQaTables(imageDocument);
        SaveWord(imageWordPath);
        SaveExcel(imageExcelPath);
        if (!await ExportSearchablePdfAsync(imagePdfPath, showErrors: false))
        {
            throw new InvalidOperationException("Image searchable PDF QA failed.");
        }

        _qaScenarios.Add(CreateQaScenario("Images", imageDocument));
        AddQaOutput("ImagesText", imageTextPath);
        AddQaOutput("ImagesTsv", imageTsvPath);
        AddQaOutput("ImagesSearchablePdf", imagePdfPath);
        AddQaOutput("ImagesWord", imageWordPath);
        AddQaOutput("ImagesExcel", imageExcelPath);

        if (_qaPendingPdfPath is null)
        {
            throw new InvalidOperationException("OCR QA requires a PDF input.");
        }

        SourceItems.Clear();
        ClearResults();
        AddSources([_qaPendingPdfPath]);
        PageRangeText.Text = "1-2";
        PdfPasswordBox.Password = string.Empty;
        var pdfDocument = await RunRecognitionAsync(showErrors: false)
            ?? throw new InvalidOperationException("PDF OCR QA did not produce a result.");
        ValidateQaText(pdfDocument, ["本地", "LGC-2026-0801", "OFFLINE OCR"]);
        var pdfTextPath = Path.Combine(exportDirectory, "pdf_ocr.txt");
        var pdfTsvPath = Path.Combine(exportDirectory, "pdf_ocr.tsv");
        var searchablePdfPath = Path.Combine(exportDirectory, "pdf_searchable.pdf");
        var pdfWordPath = Path.Combine(exportDirectory, "pdf_ocr.docx");
        var pdfExcelPath = Path.Combine(exportDirectory, "pdf_ocr.xlsx");
        SaveText(pdfTextPath);
        SaveTsv(pdfTsvPath);
        SaveWord(pdfWordPath);
        SaveExcel(pdfExcelPath);
        if (!await ExportSearchablePdfAsync(searchablePdfPath, showErrors: false))
        {
            throw new InvalidOperationException("PDF searchable PDF QA failed.");
        }

        _qaScenarios.Add(CreateQaScenario("PdfPages", pdfDocument));
        AddQaOutput("PdfText", pdfTextPath);
        AddQaOutput("PdfTsv", pdfTsvPath);
        AddQaOutput("PdfSearchablePdf", searchablePdfPath);
        AddQaOutput("PdfWord", pdfWordPath);
        AddQaOutput("PdfExcel", pdfExcelPath);
        await RunScreenshotQaAsync(exportDirectory);
        _qaSourceHashesAfter = allSources.ToDictionary(path => path, ComputeSha256, StringComparer.OrdinalIgnoreCase);
        if (!_qaSourceHashesBefore.OrderBy(item => item.Key).SequenceEqual(_qaSourceHashesAfter.OrderBy(item => item.Key)))
        {
            throw new InvalidOperationException("OCR QA modified a source file.");
        }

        ResultPageCombo.SelectedIndex = 0;
        StatusText.Text = "OCR QA 已通过：截图、表格、Word、Excel、TXT、TSV 与可搜索 PDF 均为纯本地路径";
    }

    private async Task RunScreenshotQaAsync(string exportDirectory)
    {
        var fixture = new Window
        {
            Title = "LGC 截图 OCR 测试卡",
            Width = 960,
            Height = 480,
            Left = Math.Max(SystemParameters.VirtualScreenLeft + 80, 80),
            Top = Math.Max(SystemParameters.VirtualScreenTop + 80, 80),
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Brushes.White,
            Content = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(22, 140, 227)),
                BorderThickness = new Thickness(8),
                Padding = new Thickness(56),
                Child = new TextBlock
                {
                    Text = "SCREENSHOT OCR\nLGC-2026-0803\nLOCAL ONLY",
                    Foreground = Brushes.Black,
                    Background = Brushes.White,
                    FontFamily = new FontFamily("Arial"),
                    FontSize = 58,
                    FontWeight = FontWeights.Bold,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        };

        BitmapSource selected;
        Hide();
        try
        {
            fixture.Show();
            fixture.UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Task.Delay(180);
            var capture = DesktopCaptureService.CaptureVirtualDesktop();
            var topLeft = fixture.PointToScreen(new Point(0, 0));
            var bottomRight = fixture.PointToScreen(new Point(fixture.ActualWidth, fixture.ActualHeight));
            var x = Math.Clamp((int)Math.Floor(topLeft.X - capture.Left), 0, capture.Image.PixelWidth - 1);
            var y = Math.Clamp((int)Math.Floor(topLeft.Y - capture.Top), 0, capture.Image.PixelHeight - 1);
            var right = Math.Clamp((int)Math.Ceiling(bottomRight.X - capture.Left), x + 1, capture.Image.PixelWidth);
            var bottom = Math.Clamp((int)Math.Ceiling(bottomRight.Y - capture.Top), y + 1, capture.Image.PixelHeight);
            selected = ImageEditEngine.Crop(capture.Image, new Int32Rect(x, y, right - x, bottom - y));
        }
        finally
        {
            fixture.Close();
            Show();
            Activate();
        }

        var capturePath = Path.Combine(exportDirectory, "screenshot_ocr_capture.png");
        ImageEditEngine.Save(selected, capturePath, 100);
        SourceItems.Clear();
        ClearResults();
        AddSources([capturePath]);
        EnhanceCheck.IsChecked = false;
        var screenshotDocument = await RunRecognitionAsync(showErrors: false)
            ?? throw new InvalidOperationException("Screenshot OCR QA did not produce a result.");
        ValidateQaText(screenshotDocument, ["SCREENSHOT", "OCR", "LGC-2026-0803", "LOCAL ONLY"]);
        _qaScenarios!.Add(CreateQaScenario("Screenshot", screenshotDocument));
        AddQaOutput("ScreenshotCapture", capturePath);
    }

    private static void ValidateQaText(LocalOcrDocumentResult document, IReadOnlyList<string> requiredTokens)
    {
        var text = document.ComposePlainText();
        var missing = requiredTokens.Where(token => !text.Contains(token, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException($"OCR QA missing tokens: {string.Join(", ", missing)}");
        }
    }

    private static void ValidateQaTables(LocalOcrDocumentResult document)
    {
        var table = document.Pages.SelectMany(page => page.Tables)
            .FirstOrDefault(item => item.Rows.Count >= 4 && item.ColumnCount >= 4)
            ?? throw new InvalidOperationException("OCR QA did not detect the expected four-column table.");
        var text = string.Join(' ', table.Rows.SelectMany(row => row.Cells));
        var missing = new[] { "PRODUCT", "QTY", "TOTAL", "ALPHA", "42" }
            .Where(token => !text.Contains(token, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException($"OCR table QA missing tokens: {string.Join(", ", missing)}");
        }
    }

    private static QaOcrScenario CreateQaScenario(string name, LocalOcrDocumentResult document) => new(
        name,
        document.Pages.Count,
        document.VisibleCharacterCount,
        document.MeanConfidence,
        document.LanguageCode,
        document.TotalTableCount,
        document.Pages.Select(page => new QaOcrPage(
            page.SourceName,
            page.SourcePageNumber,
            page.PixelWidth,
            page.PixelHeight,
            page.Text.Length,
            page.MeanConfidence,
            page.Tables.Count)).ToArray());

    private void AddQaOutput(string name, string path)
    {
        _qaOutputs!.Add(new QaOcrOutput(name, path, new FileInfo(path).Length, ComputeSha256(path)));
    }

    public void WriteQaReport(string outputPath)
    {
        if (!_qaMode || _qaScenarios is null || _qaOutputs is null || _qaSourceHashesBefore is null || _qaSourceHashesAfter is null)
        {
            throw new InvalidOperationException("OCR QA has not completed.");
        }

        var modelFiles = Directory.EnumerateFiles(_service.DataPath, "*", SearchOption.TopDirectoryOnly)
            .Concat(_service.RapidModelPaths)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => new
            {
                name = Path.GetFileName(path),
                bytes = new FileInfo(path).Length,
                sha256 = ComputeSha256(path)
            })
            .ToArray();
        var nativePath = Path.Combine(AppContext.BaseDirectory, Environment.Is64BitProcess ? "x64" : "x86", "tesseract55.dll");
        var report = new
        {
            status = "passed",
            engine = "RapidOcrNet PP-OCRv6 Small + TesseractOCR",
            engineAssemblyVersion = typeof(TesseractOCR.Engine).Assembly.GetName().Version?.ToString(),
            nativeRuntimePresent = File.Exists(nativePath),
            nativeRuntimePath = nativePath,
            modelFiles,
            sourceCount = _qaSourceHashesBefore.Count,
            sourcePreserved = _qaSourceHashesBefore.OrderBy(item => item.Key).SequenceEqual(_qaSourceHashesAfter.OrderBy(item => item.Key)),
            scenarios = _qaScenarios,
            outputs = _qaOutputs,
            searchablePdfGenerated = _qaOutputs.Count(output => output.Name.EndsWith("SearchablePdf", StringComparison.Ordinal)) == 2,
            wordGenerated = _qaOutputs.Count(output => output.Name.EndsWith("Word", StringComparison.Ordinal)) == 2,
            excelGenerated = _qaOutputs.Count(output => output.Name.EndsWith("Excel", StringComparison.Ordinal)) == 2,
            screenshotCaptureGenerated = _qaOutputs.Any(output => string.Equals(output.Name, "ScreenshotCapture", StringComparison.Ordinal)),
            screenshotHotkey = new
            {
                enabled = _screenshotHotkeyService.Preferences.Enabled,
                gesture = _screenshotHotkeyService.Preferences.Gesture.ToDisplayString(),
                registered = _screenshotHotkeyService.IsRegistered,
                conflictWarning = _screenshotHotkeyService.WarningMessage
            },
            structuredTableCount = _qaScenarios.Sum(scenario => scenario.TableCount),
            offline = true
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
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
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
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

public sealed class OcrSourceItem
{
    public OcrSourceItem(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
    }

    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public bool IsPdf => string.Equals(System.IO.Path.GetExtension(Path), ".pdf", StringComparison.OrdinalIgnoreCase);
    public string KindLabel => IsPdf ? "PDF" : "图";
    public string Detail => IsPdf ? "PDF 文档" : (System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant() + " 图片");
}

public sealed class OcrPageViewItem : INotifyPropertyChanged
{
    private string _text;

    internal OcrPageViewItem(LocalOcrPageResult page)
    {
        SourcePath = page.SourcePath;
        SourcePageNumber = page.SourcePageNumber;
        PreviewPath = page.PreviewPath;
        PixelWidth = page.PixelWidth;
        PixelHeight = page.PixelHeight;
        _text = page.Text;
        TsvText = page.TsvText;
        MeanConfidence = page.MeanConfidence;
        Tables = page.Tables;
        DisplayName = page.DisplayName;
    }

    public string SourcePath { get; }
    public string SourceName => System.IO.Path.GetFileName(SourcePath);
    public int SourcePageNumber { get; }
    public string PreviewPath { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public string TsvText { get; }
    public float MeanConfidence { get; }
    public IReadOnlyList<OcrDetectedTable> Tables { get; }
    public string DisplayName { get; }
    public int VisibleCharacterCount => Text.Count(character => !char.IsWhiteSpace(character));

    public string Text
    {
        get => _text;
        set
        {
            if (!string.Equals(_text, value, StringComparison.Ordinal))
            {
                _text = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VisibleCharacterCount)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed record QaOcrScenario(
    string Name,
    int PageCount,
    int VisibleCharacterCount,
    float MeanConfidence,
    string LanguageCode,
    int TableCount,
    IReadOnlyList<QaOcrPage> Pages);

internal sealed record QaOcrPage(
    string SourceName,
    int SourcePageNumber,
    int PixelWidth,
    int PixelHeight,
    int TextLength,
    float MeanConfidence,
    int TableCount);

internal sealed record QaOcrOutput(string Name, string Path, long Bytes, string Sha256);
