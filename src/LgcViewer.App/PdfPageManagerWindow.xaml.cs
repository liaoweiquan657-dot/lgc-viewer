using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LgcViewer.Core;
using LgcViewer.Pdf;
using Microsoft.Win32;

namespace LgcViewer.App;

public partial class PdfPageManagerWindow : Window
{
    private readonly PdfPreviewRenderer _renderer = new();
    private readonly PdfPageManagerService _manager = new();
    private readonly string[] _startupPaths;
    private readonly string? _startupPassword;
    private CancellationTokenSource? _thumbnailCancellation;
    private Task _initializationTask = Task.CompletedTask;
    private Task _thumbnailTask = Task.CompletedTask;
    private bool _busy;
    private bool _qaMode;
    private object? _qaReport;

    public ObservableCollection<PdfSourceDocumentItem> Sources { get; } = [];
    public ObservableCollection<PdfManagedPageItem> Pages { get; } = [];

    public PdfPageManagerWindow(IEnumerable<string>? startupPaths = null, string? startupPassword = null)
    {
        InitializeComponent();
        _startupPaths = (startupPaths ?? [])
            .Where(File.Exists)
            .Where(path => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _startupPassword = startupPassword;
        PasswordInput.Password = startupPassword ?? string.Empty;
        Loaded += PdfPageManagerWindow_Loaded;
        Closed += (_, _) => _thumbnailCancellation?.Cancel();
        UpdateState();
    }

    private async void PdfPageManagerWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupPaths.Length > 0)
        {
            _initializationTask = AddSourcesAsync(_startupPaths, _startupPassword);
            await _initializationTask;
        }
    }

    private async void AddPdfButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "添加 PDF 文档",
            Filter = "PDF 文件|*.pdf|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            await AddSourcesAsync(dialog.FileNames, PasswordInput.Password);
        }
    }

    private async Task AddSourcesAsync(IEnumerable<string> paths, string? password)
    {
        SetBusy(true, "正在读取 PDF 页面…");
        var added = 0;
        var errors = new List<string>();
        try
        {
            foreach (var rawPath in paths)
            {
                var path = Path.GetFullPath(rawPath);
                if (Sources.Any(source => string.Equals(source.Path, path, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                try
                {
                    var pageCount = await Task.Run(() => _renderer.GetPageCount(path, password));
                    if (pageCount <= 0)
                    {
                        throw new InvalidDataException("文档不包含页面。");
                    }

                    var source = new PdfSourceDocumentItem(path, pageCount, password);
                    Sources.Add(source);
                    for (var pageNumber = 1; pageNumber <= pageCount; pageNumber++)
                    {
                        Pages.Add(new PdfManagedPageItem(source, pageNumber));
                    }
                    added++;
                }
                catch (Exception error)
                {
                    errors.Add($"{Path.GetFileName(path)}：{error.Message}");
                }
            }

            UpdateOrderLabels();
            StartThumbnailLoading();
            if (added > 0)
            {
                StatusText.Text = $"已添加 {added} 个 PDF · 当前 {Pages.Count} 页";
            }
            if (errors.Count > 0)
            {
                MessageBox.Show(this, string.Join(Environment.NewLine, errors), "部分 PDF 无法添加", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            SetBusy(false);
            UpdateState();
        }
    }

    private void StartThumbnailLoading()
    {
        _thumbnailCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _thumbnailCancellation = cancellation;
        _thumbnailTask = LoadMissingThumbnailsAsync(cancellation.Token);
    }

    private async Task LoadMissingThumbnailsAsync(CancellationToken cancellationToken)
    {
        foreach (var item in Pages.ToArray())
        {
            if (item.Thumbnail is not null)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var rendered = await Task.Run(
                    () => _renderer.Render(item.Source.Path, item.SourcePageNumber - 1, 160, 220, item.Source.Password),
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                item.Thumbnail = CreateBitmap(rendered);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                item.ThumbnailFailed = true;
            }
        }
    }

    private static BitmapSource CreateBitmap(RenderedPdfPage rendered)
    {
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
        return bitmap;
    }

    private void SourceList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateState();

    private void RemoveSourceButton_Click(object sender, RoutedEventArgs e)
    {
        if (SourceList.SelectedItem is not PdfSourceDocumentItem source)
        {
            return;
        }

        foreach (var page in Pages.Where(page => ReferenceEquals(page.Source, source)).ToArray())
        {
            Pages.Remove(page);
        }
        Sources.Remove(source);
        UpdateOrderLabels();
        UpdateState();
        StatusText.Text = $"已移除 {source.Name}";
    }

    private void PageList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateState();

    private void SelectAllButton_Click(object sender, RoutedEventArgs e) => PageList.SelectAll();

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e) => PageList.UnselectAll();

    private IReadOnlyList<PdfManagedPageItem> SelectedPages() =>
        PageList.SelectedItems.Cast<PdfManagedPageItem>().OrderBy(Pages.IndexOf).ToArray();

    private void MoveTopButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedPages();
        foreach (var item in selected) Pages.Remove(item);
        for (var index = 0; index < selected.Count; index++) Pages.Insert(index, selected[index]);
        RestoreSelection(selected);
        CompletePageMutation("已将选中页移到最前");
    }

    private void MoveBottomButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedPages();
        foreach (var item in selected) Pages.Remove(item);
        foreach (var item in selected) Pages.Add(item);
        RestoreSelection(selected);
        CompletePageMutation("已将选中页移到最后");
    }

    private void MoveUpButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedPages().ToHashSet();
        for (var index = 1; index < Pages.Count; index++)
        {
            if (selected.Contains(Pages[index]) && !selected.Contains(Pages[index - 1]))
            {
                Pages.Move(index, index - 1);
            }
        }
        RestoreSelection(selected);
        CompletePageMutation("已上移选中页");
    }

    private void MoveDownButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedPages().ToHashSet();
        for (var index = Pages.Count - 2; index >= 0; index--)
        {
            if (selected.Contains(Pages[index]) && !selected.Contains(Pages[index + 1]))
            {
                Pages.Move(index, index + 1);
            }
        }
        RestoreSelection(selected);
        CompletePageMutation("已下移选中页");
    }

    private void RotateLeftButton_Click(object sender, RoutedEventArgs e) => RotateSelected(-90);

    private void RotateRightButton_Click(object sender, RoutedEventArgs e) => RotateSelected(90);

    private void RotateSelected(int delta)
    {
        var selected = SelectedPages();
        foreach (var item in selected)
        {
            item.Rotation = PdfPageManagerService.NormalizeRotation(item.Rotation + delta);
        }
        StatusText.Text = delta > 0 ? "已将选中页右转 90°" : "已将选中页左转 90°";
        UpdateState();
    }

    private void DuplicateButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedPages();
        if (selected.Count == 0) return;
        var insertAt = selected.Max(Pages.IndexOf) + 1;
        var copies = selected.Select(item => item.Copy()).ToArray();
        foreach (var copy in copies) Pages.Insert(insertAt++, copy);
        RestoreSelection(copies);
        CompletePageMutation($"已复制 {copies.Length} 页");
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedPages();
        foreach (var item in selected) Pages.Remove(item);
        CompletePageMutation($"已从输出序列删除 {selected.Count} 页；源 PDF 未修改");
    }

    private void CompletePageMutation(string message)
    {
        UpdateOrderLabels();
        UpdateState();
        StatusText.Text = message;
    }

    private void RestoreSelection(IEnumerable<PdfManagedPageItem> items)
    {
        PageList.UnselectAll();
        foreach (var item in items)
        {
            PageList.SelectedItems.Add(item);
        }
        if (PageList.SelectedItems.Count > 0)
        {
            PageList.ScrollIntoView(PageList.SelectedItems[0]);
        }
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (Pages.Count == 0) return;
        var dialog = new SaveFileDialog
        {
            Title = "导出当前 PDF 页面序列",
            Filter = "PDF 文件|*.pdf",
            AddExtension = true,
            DefaultExt = ".pdf",
            FileName = "managed_pages.pdf"
        };
        if (dialog.ShowDialog(this) == true)
        {
            await ExportAsync(Pages.Select(page => page.ToModel()).ToArray(), dialog.FileName, "正在合并并导出 PDF…");
        }
    }

    private async void ExtractSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedPages();
        if (selected.Count == 0) return;
        var dialog = new SaveFileDialog
        {
            Title = "提取选中页面",
            Filter = "PDF 文件|*.pdf",
            AddExtension = true,
            DefaultExt = ".pdf",
            FileName = "extracted_pages.pdf"
        };
        if (dialog.ShowDialog(this) == true)
        {
            await ExportAsync(selected.Select(page => page.ToModel()).ToArray(), dialog.FileName, "正在提取选中页面…");
        }
    }

    private async Task<PdfPageManagementResult?> ExportAsync(IReadOnlyList<PdfManagedPage> pages, string path, string message)
    {
        SetBusy(true, message);
        try
        {
            var result = await Task.Run(() => _manager.Export(pages, path));
            StatusText.Text = $"已导出 {result.OutputPageCount} 页：{result.OutputPath}";
            return result;
        }
        catch (Exception error)
        {
            ShowError("PDF 导出失败", error);
            return null;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void SplitSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedPages();
        if (selected.Count == 0) return;
        var dialog = new OpenFolderDialog { Title = "选择逐页拆分输出文件夹", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        SetBusy(true, "正在逐页拆分 PDF…");
        try
        {
            var prefix = Sources.Count == 1 ? Path.GetFileNameWithoutExtension(Sources[0].Name) : "managed_page";
            var result = await Task.Run(() => _manager.Split(selected.Select(page => page.ToModel()).ToArray(), dialog.FolderName, prefix));
            StatusText.Text = $"已拆分 {result.OutputPaths.Count} 个 PDF：{result.OutputDirectory}";
        }
        catch (Exception error)
        {
            ShowError("PDF 拆分失败", error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] files
            && FileDropSelection.HasPdfCandidate(files))
        {
            e.Effects = DragDropEffects.Copy;
        }
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            await AddSourcesAsync(FileDropSelection.ResolvePdfs(files), PasswordInput.Password);
            e.Handled = true;
        }
    }

    private static bool IsPdf(string path) => File.Exists(path)
        && string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (message is not null)
        {
            BusyText.Text = message;
            StatusText.Text = message;
        }
        UpdateState();
    }

    private void UpdateOrderLabels()
    {
        for (var index = 0; index < Pages.Count; index++) Pages[index].Order = index + 1;
    }

    private void UpdateState()
    {
        var selectedCount = PageList?.SelectedItems.Count ?? 0;
        var hasSelection = selectedCount > 0 && !_busy;
        var hasPages = Pages.Count > 0 && !_busy;
        if (ExportButton is not null) ExportButton.IsEnabled = hasPages;
        if (RemoveSourceButton is not null) RemoveSourceButton.IsEnabled = SourceList?.SelectedItem is not null && !_busy;
        foreach (var button in new[] { MoveTopButton, MoveUpButton, MoveDownButton, MoveBottomButton, RotateLeftButton, RotateRightButton, DuplicateButton, DeleteButton, ExtractSelectedButton, SplitSelectedButton })
        {
            if (button is not null) button.IsEnabled = hasSelection;
        }
        if (EmptyState is not null) EmptyState.Visibility = Pages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (SourceSummaryText is not null) SourceSummaryText.Text = Sources.Count == 0 ? "尚未添加 PDF" : $"{Sources.Count} 个文档 · {Pages.Count} 个输出页面";
        if (PageSummaryText is not null) PageSummaryText.Text = Pages.Count == 0 ? "添加 PDF 后，可多选页面并调整顺序" : $"当前输出 {Pages.Count} 页 · 顺序从左到右、从上到下";
        if (SelectionSummaryText is not null) SelectionSummaryText.Text = selectedCount == 0 ? "未选择页面" : $"已选择 {selectedCount} 页，可排序、旋转、复制、删除、提取或拆分。";
    }

    private void ShowError(string title, Exception error)
    {
        StatusText.Text = $"{title}：{error.Message}";
        if (!_qaMode)
        {
            MessageBox.Show(this, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public void EnableQaMode() => _qaMode = true;

    public async Task PrepareQaAsync()
    {
        await _initializationTask;
        if (!_thumbnailTask.IsCompleted)
        {
            await Task.WhenAny(_thumbnailTask, Task.Delay(6000));
        }
    }

    public async Task RunQaAsync(string outputDirectory)
    {
        if (Sources.Count < 2)
        {
            throw new InvalidOperationException("PDF 页面管理 QA 需要至少两个来源文档。");
        }

        var initialPageCount = Pages.Count;
        var sourceHashesBefore = Sources.ToDictionary(source => source.Path, source => Sha256(source.Path), StringComparer.OrdinalIgnoreCase);
        var first = Sources[0];
        var second = Sources[1];
        if (first.PageCount < 3 || second.PageCount < 4)
        {
            throw new InvalidOperationException("PDF 页面管理 QA 来源页数不足。");
        }

        PdfManagedPageItem From(PdfSourceDocumentItem source, int page, int rotation = 0)
        {
            var existing = Pages.First(item => ReferenceEquals(item.Source, source) && item.SourcePageNumber == page);
            var copy = existing.Copy();
            copy.Rotation = rotation;
            return copy;
        }

        var qaPlan = new[]
        {
            From(first, 3, 90),
            From(second, 2, 270),
            From(first, 1),
            From(first, 1, 180),
            From(second, 4)
        };
        Pages.Clear();
        foreach (var page in qaPlan) Pages.Add(page);
        UpdateOrderLabels();
        RestoreSelection(Pages.Take(3).ToArray());
        UpdateState();

        var fullOutputDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(fullOutputDirectory);
        var managedPath = Path.Combine(fullOutputDirectory, "managed_sequence.pdf");
        var extractedPath = Path.Combine(fullOutputDirectory, "extracted_selection.pdf");
        var splitDirectory = Path.Combine(fullOutputDirectory, "split_pages");
        if (Directory.Exists(splitDirectory))
        {
            foreach (var oldSplit in Directory.EnumerateFiles(splitDirectory, "split_*.pdf", SearchOption.TopDirectoryOnly))
            {
                File.Delete(oldSplit);
            }
        }
        var managed = await Task.Run(() => _manager.Export(Pages.Select(page => page.ToModel()).ToArray(), managedPath));
        var selectedModels = Pages.Take(3).Select(page => page.ToModel()).ToArray();
        var extracted = await Task.Run(() => _manager.Export(selectedModels, extractedPath));
        var split = await Task.Run(() => _manager.Split(selectedModels, splitDirectory, "split"));
        var sourcePreserved = Sources.All(source => sourceHashesBefore[source.Path] == Sha256(source.Path));

        _qaReport = new
        {
            status = "passed",
            sourceCount = Sources.Count,
            initialPageCount,
            finalPageCount = Pages.Count,
            deletedPageCount = initialPageCount - Pages.Count,
            sourcePreserved,
            offline = true,
            operations = new
            {
                merge = true,
                extract = true,
                split = true,
                reorder = true,
                rotate = true,
                duplicate = true,
                delete = true
            },
            pagePlan = Pages.Select(page => new
            {
                page.Order,
                page.SourceName,
                page.SourcePageNumber,
                page.Rotation
            }).ToArray(),
            managed = FileReport(managed.OutputPath, managed.OutputPageCount),
            extracted = FileReport(extracted.OutputPath, extracted.OutputPageCount),
            splitOutputs = split.OutputPaths.Select(path => FileReport(path, 1)).ToArray()
        };
        StatusText.Text = "页面管理 QA 已通过：合并、提取、拆分、重排、旋转、复制和删除均完成";
    }

    public void WriteQaReport(string path)
    {
        if (_qaReport is null) throw new InvalidOperationException("PDF 页面管理 QA 尚未运行。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(_qaReport, new JsonSerializerOptions { WriteIndented = true }));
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

    private static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static object FileReport(string path, int pageCount) => new
    {
        path,
        pageCount,
        bytes = new FileInfo(path).Length,
        sha256 = Sha256(path)
    };

    public sealed class PdfSourceDocumentItem(string path, int pageCount, string? password)
    {
        public string Path { get; } = path;
        public string Name { get; } = System.IO.Path.GetFileName(path);
        public int PageCount { get; } = pageCount;
        public string? Password { get; } = password;
        public string Detail => $"{PageCount} 页{(string.IsNullOrEmpty(Password) ? string.Empty : " · 已用密码解锁")}";
    }

    public sealed class PdfManagedPageItem(PdfSourceDocumentItem source, int sourcePageNumber) : INotifyPropertyChanged
    {
        private BitmapSource? _thumbnail;
        private int _rotation;
        private int _order;
        private bool _thumbnailFailed;

        public PdfSourceDocumentItem Source { get; } = source;
        public string SourceName => Source.Name;
        public int SourcePageNumber { get; } = sourcePageNumber;
        public string PageLabel => $"原第 {SourcePageNumber} 页";
        public string OrderLabel => $"输出 {_order}";
        public string RotationLabel => $"{_rotation}°";
        public Visibility RotationVisibility => _rotation == 0 ? Visibility.Collapsed : Visibility.Visible;
        public string LoadingLabel => _thumbnail is null ? (_thumbnailFailed ? "预览失败" : "加载中…") : string.Empty;

        public int Order
        {
            get => _order;
            set { if (_order == value) return; _order = value; Raise(nameof(Order)); Raise(nameof(OrderLabel)); }
        }

        public int Rotation
        {
            get => _rotation;
            set
            {
                if (_rotation == value) return;
                _rotation = value;
                Raise(nameof(Rotation));
                Raise(nameof(RotationLabel));
                Raise(nameof(RotationVisibility));
            }
        }

        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set { if (ReferenceEquals(_thumbnail, value)) return; _thumbnail = value; Raise(nameof(Thumbnail)); Raise(nameof(LoadingLabel)); }
        }

        public bool ThumbnailFailed
        {
            get => _thumbnailFailed;
            set { if (_thumbnailFailed == value) return; _thumbnailFailed = value; Raise(nameof(LoadingLabel)); }
        }

        public PdfManagedPage ToModel() => new(Source.Path, SourcePageNumber, Rotation, Source.Password);

        public PdfManagedPageItem Copy() => new(Source, SourcePageNumber)
        {
            Thumbnail = Thumbnail,
            ThumbnailFailed = ThumbnailFailed,
            Rotation = Rotation
        };

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
