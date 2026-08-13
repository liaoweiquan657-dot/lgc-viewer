using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LgcViewer.Core;
using LgcViewer.Pdf;
using Microsoft.Win32;

namespace LgcViewer.App;

public partial class PdfReaderWindow : Window
{
    private const int PageCacheLimit = 6;
    private readonly PdfPreviewRenderer _renderer = new();
    private readonly ObservableCollection<PdfPageListItem> _pages = [];
    private readonly Dictionary<int, BitmapSource> _pageCache = [];
    private readonly LinkedList<int> _pageCacheOrder = [];
    private readonly string? _startupPath;
    private CancellationTokenSource? _pageCancellation;
    private CancellationTokenSource? _thumbnailCancellation;
    private Task _initializationTask = Task.CompletedTask;
    private Task _currentPageTask = Task.CompletedTask;
    private Task _thumbnailTask = Task.CompletedTask;
    private string? _inputPath;
    private string? _pendingInputPath;
    private BitmapSource? _currentBitmap;
    private int _currentPageIndex = -1;
    private int _rotation;
    private double _zoom = 1;
    private bool _fitMode = true;
    private bool _busy;
    private bool _suppressSelection;

    public PdfReaderWindow(string? startupPath = null, string? startupPassword = null)
    {
        InitializeComponent();
        _startupPath = startupPath;
        PasswordInput.Password = startupPassword ?? string.Empty;
        ThumbnailList.ItemsSource = _pages;
        Loaded += PdfReaderWindow_Loaded;
        Closed += (_, _) =>
        {
            _pageCancellation?.Cancel();
            _thumbnailCancellation?.Cancel();
        };
    }

    private async void PdfReaderWindow_Loaded(object sender, RoutedEventArgs e)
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

    private async void UnlockButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingInputPath is not null)
        {
            await LoadInputAsync(_pendingInputPath);
        }
    }

    private async Task LoadInputAsync(string path)
    {
        var fullPath = Path.GetFullPath(path);
        _pendingInputPath = fullPath;
        _pageCancellation?.Cancel();
        _thumbnailCancellation?.Cancel();
        try
        {
            SetBusy(true, "正在读取 PDF…");
            var password = PasswordInput.Password;
            var pageCount = await Task.Run(() => _renderer.GetPageCount(fullPath, password));
            if (pageCount <= 0)
            {
                throw new InvalidDataException("PDF 不包含可阅读页面。");
            }

            _inputPath = fullPath;
            _pageCache.Clear();
            _pageCacheOrder.Clear();
            _pages.Clear();
            for (var index = 0; index < pageCount; index++)
            {
                _pages.Add(new PdfPageListItem(index));
            }

            InputNameText.Text = Path.GetFileName(fullPath);
            InputNameText.ToolTip = fullPath;
            InputInfoText.Text = $"{pageCount} 页";
            PageCountText.Text = $"/ {pageCount}";
            Title = $"{Path.GetFileName(fullPath)} - PDF 阅读 - LGC 看图";
            EnableDocumentCommands(true);
            _rotation = 0;
            _fitMode = true;
            _currentPageTask = LoadPageAsync(0);
            await _currentPageTask;
            StartThumbnailLoading();
            StatusText.Text = $"已载入 {Path.GetFileName(fullPath)} · {pageCount} 页";
        }
        catch (Exception error)
        {
            _inputPath = null;
            EnableDocumentCommands(false);
            InputNameText.Text = Path.GetFileName(fullPath);
            InputNameText.ToolTip = fullPath;
            InputInfoText.Text = "无法读取；如已加密，请输入密码后解锁";
            ShowError("无法打开 PDF", error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task LoadPageAsync(int index)
    {
        if (_inputPath is null || index < 0 || index >= _pages.Count)
        {
            return;
        }

        _pageCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _pageCancellation = cancellation;
        try
        {
            SetBusy(true, $"正在渲染第 {index + 1} 页…");
            if (!_pageCache.TryGetValue(index, out var bitmap))
            {
                var path = _inputPath;
                var password = PasswordInput.Password;
                var rendered = await Task.Run(() => _renderer.Render(path, index, 1800, 2400, password), cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                bitmap = CreateBitmap(rendered);
                AddPageToCache(index, bitmap);
            }
            else
            {
                TouchPageCache(index);
            }

            cancellation.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_pageCancellation, cancellation))
            {
                return;
            }

            _currentPageIndex = index;
            _currentBitmap = bitmap;
            PageImage.Source = bitmap;
            PageBorder.Visibility = Visibility.Visible;
            EmptyState.Visibility = Visibility.Collapsed;
            PageInfoChip.Visibility = Visibility.Visible;
            PageNumberText.Text = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _suppressSelection = true;
            ThumbnailList.SelectedIndex = index;
            _suppressSelection = false;
            ThumbnailList.ScrollIntoView(_pages[index]);
            UpdatePageNavigation();
            if (_fitMode)
            {
                _ = Dispatcher.BeginInvoke(FitPage, System.Windows.Threading.DispatcherPriority.Loaded);
            }
            else
            {
                UpdatePageView();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_pageCancellation, cancellation))
            {
                ShowError("渲染页面失败", error);
            }
        }
        finally
        {
            if (ReferenceEquals(_pageCancellation, cancellation))
            {
                _pageCancellation = null;
                SetBusy(false);
            }
            cancellation.Dispose();
        }
    }

    private void StartThumbnailLoading()
    {
        _thumbnailCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _thumbnailCancellation = cancellation;
        _thumbnailTask = LoadThumbnailsAsync(cancellation.Token);
    }

    private async Task LoadThumbnailsAsync(CancellationToken cancellationToken)
    {
        if (_inputPath is null)
        {
            return;
        }

        var path = _inputPath;
        var password = PasswordInput.Password;
        foreach (var item in _pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var rendered = await Task.Run(
                    () => _renderer.Render(path, item.Index, 150, 210, password),
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                item.Thumbnail = CreateBitmap(rendered);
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

    private void AddPageToCache(int index, BitmapSource bitmap)
    {
        _pageCache[index] = bitmap;
        TouchPageCache(index);
        while (_pageCacheOrder.Count > PageCacheLimit)
        {
            var oldest = _pageCacheOrder.First!.Value;
            _pageCacheOrder.RemoveFirst();
            _pageCache.Remove(oldest);
        }
    }

    private void TouchPageCache(int index)
    {
        var node = _pageCacheOrder.Find(index);
        if (node is not null)
        {
            _pageCacheOrder.Remove(node);
        }
        _pageCacheOrder.AddLast(index);
    }

    private async void ThumbnailList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || ThumbnailList.SelectedIndex < 0 || ThumbnailList.SelectedIndex == _currentPageIndex)
        {
            return;
        }

        _currentPageTask = LoadPageAsync(ThumbnailList.SelectedIndex);
        await _currentPageTask;
    }

    private async void PreviousPageButton_Click(object sender, RoutedEventArgs e) => await NavigatePageAsync(-1);

    private async void NextPageButton_Click(object sender, RoutedEventArgs e) => await NavigatePageAsync(1);

    private async Task NavigatePageAsync(int delta)
    {
        if (_pages.Count == 0)
        {
            return;
        }

        var next = Math.Clamp(_currentPageIndex + delta, 0, _pages.Count - 1);
        if (next == _currentPageIndex)
        {
            return;
        }

        _currentPageTask = LoadPageAsync(next);
        await _currentPageTask;
    }

    private async void PageNumberText_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        if (!int.TryParse(PageNumberText.Text, out var pageNumber) || pageNumber < 1 || pageNumber > _pages.Count)
        {
            MessageBox.Show(this, $"请输入 1 到 {_pages.Count} 之间的页码。", "页码无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            PageNumberText.Text = (_currentPageIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            _currentPageTask = LoadPageAsync(pageNumber - 1);
            await _currentPageTask;
        }
        e.Handled = true;
    }

    private void FitPageButton_Click(object sender, RoutedEventArgs e) => FitPage();

    private void ActualSizeButton_Click(object sender, RoutedEventArgs e)
    {
        _fitMode = false;
        _zoom = 1;
        UpdatePageView();
    }

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => ChangeZoom(1 / 1.15);

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => ChangeZoom(1.15);

    private void RotateLeftButton_Click(object sender, RoutedEventArgs e)
    {
        _rotation = ViewportMath.NormalizeRotation(_rotation - 90);
        if (_fitMode) FitPage(); else UpdatePageView();
    }

    private void RotateRightButton_Click(object sender, RoutedEventArgs e)
    {
        _rotation = ViewportMath.NormalizeRotation(_rotation + 90);
        if (_fitMode) FitPage(); else UpdatePageView();
    }

    private void ChangeZoom(double factor)
    {
        if (_currentBitmap is null)
        {
            return;
        }

        _fitMode = false;
        _zoom = ViewportMath.ClampZoom(_zoom * factor);
        UpdatePageView();
    }

    private void FitPage()
    {
        if (_currentBitmap is null || PageScrollViewer.ViewportWidth <= 0 || PageScrollViewer.ViewportHeight <= 0)
        {
            return;
        }

        _fitMode = true;
        _zoom = ViewportMath.CalculateFitZoom(
            _currentBitmap.PixelWidth,
            _currentBitmap.PixelHeight,
            Math.Max(1, PageScrollViewer.ViewportWidth - 52),
            Math.Max(1, PageScrollViewer.ViewportHeight - 52),
            _rotation,
            0);
        UpdatePageView();
    }

    private void UpdatePageView()
    {
        if (_currentBitmap is null)
        {
            return;
        }

        PageImage.Width = _currentBitmap.PixelWidth * _zoom;
        PageImage.Height = _currentBitmap.PixelHeight * _zoom;
        PageImage.LayoutTransform = new RotateTransform(_rotation);
        ZoomText.Text = $"{_zoom * 100:0.#}%";
        PageInfoText.Text = $"第 {_currentPageIndex + 1} / {_pages.Count} 页 · {_rotation}°";
        StatusText.Text = $"{Path.GetFileName(_inputPath)} · 第 {_currentPageIndex + 1} / {_pages.Count} 页";
    }

    private void UpdatePageNavigation()
    {
        PreviousPageButton.IsEnabled = !_busy && _currentPageIndex > 0;
        NextPageButton.IsEnabled = !_busy && _currentPageIndex >= 0 && _currentPageIndex < _pages.Count - 1;
    }

    private void EnableDocumentCommands(bool enabled)
    {
        PageNumberText.IsEnabled = enabled;
        FitPageButton.IsEnabled = enabled;
        ActualSizeButton.IsEnabled = enabled;
        ZoomOutButton.IsEnabled = enabled;
        ZoomInButton.IsEnabled = enabled;
        RotateLeftButton.IsEnabled = enabled;
        RotateRightButton.IsEnabled = enabled;
        DocumentToolsButton.IsEnabled = enabled;
        ManagePagesButton.IsEnabled = enabled;
        ImposeButton.IsEnabled = enabled;
        MoreToolsButton.IsEnabled = enabled;
        UpdatePageNavigation();
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (message is not null)
        {
            BusyText.Text = message;
            StatusText.Text = message;
        }
        UpdatePageNavigation();
    }

    private void PageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            return;
        }

        ChangeZoom(e.Delta > 0 ? 1.15 : 1 / 1.15);
        e.Handled = true;
    }

    private void PageScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitMode)
        {
            FitPage();
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var useOverflowMenu = ActualWidth < 1320;
        ModeButtonsPanel.Visibility = useOverflowMenu ? Visibility.Collapsed : Visibility.Visible;
        MoreToolsButton.Visibility = useOverflowMenu ? Visibility.Visible : Visibility.Collapsed;
        MoreToolsButton.IsEnabled = DocumentToolsButton.IsEnabled
            || ManagePagesButton.IsEnabled
            || ImposeButton.IsEnabled;
    }

    private void MoreToolsButton_Click(object sender, RoutedEventArgs e)
    {
        if (MoreToolsButton.ContextMenu is null)
        {
            return;
        }

        MoreDocumentToolsMenuItem.IsEnabled = DocumentToolsButton.IsEnabled;
        MoreManagePagesMenuItem.IsEnabled = ManagePagesButton.IsEnabled;
        MoreImposeMenuItem.IsEnabled = ImposeButton.IsEnabled;
        MoreToolsButton.ContextMenu.PlacementTarget = MoreToolsButton;
        MoreToolsButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        MoreToolsButton.ContextMenu.IsOpen = true;
    }

    private void ImposeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inputPath is null)
        {
            return;
        }

        new PdfImpositionWindow(_inputPath, PasswordInput.Password) { Owner = this }.ShowDialog();
    }

    private void ManagePagesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inputPath is null) return;
        new PdfPageManagerWindow([_inputPath], PasswordInput.Password) { Owner = this }.ShowDialog();
    }

    private void DocumentToolsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inputPath is null) return;
        new PdfDocumentToolsWindow(_inputPath, PasswordInput.Password) { Owner = this }.ShowDialog();
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.O)
        {
            OpenPdfButton_Click(sender, e);
            e.Handled = true;
            return;
        }


        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            && e.Key == Key.P)
        {
            ManagePagesButton_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            && e.Key == Key.A)
        {
            DocumentToolsButton_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (e.OriginalSource is TextBox or PasswordBox)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
            case Key.PageUp:
                await NavigatePageAsync(-1);
                e.Handled = true;
                break;
            case Key.Right:
            case Key.PageDown:
                await NavigatePageAsync(1);
                e.Handled = true;
                break;
            case Key.Add:
            case Key.OemPlus:
                ChangeZoom(1.15);
                e.Handled = true;
                break;
            case Key.Subtract:
            case Key.OemMinus:
                ChangeZoom(1 / 1.15);
                e.Handled = true;
                break;
            case Key.D1:
            case Key.NumPad1:
                FitPage();
                e.Handled = true;
                break;
            case Key.D2:
            case Key.NumPad2:
                ActualSizeButton_Click(sender, e);
                e.Handled = true;
                break;
            case Key.R:
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) RotateLeftButton_Click(sender, e);
                else RotateRightButton_Click(sender, e);
                e.Handled = true;
                break;
        }
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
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
            var path = FileDropSelection.FirstPdf(files);
            if (path is not null)
            {
                await LoadInputAsync(path);
                e.Handled = true;
            }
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
        await _currentPageTask;
        if (!_thumbnailTask.IsCompleted)
        {
            await Task.WhenAny(_thumbnailTask, Task.Delay(1500));
        }
    }

    public async Task ApplyQaStateAsync(string state)
    {
        switch (state.ToLowerInvariant())
        {
            case "reader-page-3":
                _currentPageTask = LoadPageAsync(Math.Min(2, _pages.Count - 1));
                await _currentPageTask;
                break;
            case "rotate-right":
                RotateRightButton_Click(this, new RoutedEventArgs());
                break;
            case "zoom":
                ChangeZoom(1.8);
                break;
            default:
                FitPage();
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

    private sealed class PdfPageListItem(int index) : INotifyPropertyChanged
    {
        private BitmapSource? _thumbnail;

        public int Index { get; } = index;

        public string PageLabel => $"第 {Index + 1} 页";

        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                if (ReferenceEquals(_thumbnail, value)) return;
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
