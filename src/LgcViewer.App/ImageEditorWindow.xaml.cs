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

public partial class ImageEditorWindow : Window
{
    private const int MaximumHistoryStates = 16;
    private const long MaximumHistoryBytes = 256L * 1024 * 1024;

    private enum SelectionMode
    {
        None,
        Crop,
        Mosaic
    }

    private string _sourcePath;
    private readonly List<byte[]> _history = [];
    private readonly List<string> _appliedOperations = [];
    private readonly List<string> _qaEngineChecks = [];
    private readonly List<ImageEditorQaExport> _qaExports = [];
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private BitmapSource? _bitmap;
    private byte[]? _originalSnapshot;
    private int _historyIndex = -1;
    private int _savedHistoryIndex = -1;
    private bool _busy = true;
    private bool _updatingSizeFields;
    private bool _allowClose;
    private bool _isSelecting;
    private SelectionMode _selectionMode;
    private Point _selectionStart;
    private Point _selectionEnd;
    private Int32Rect? _pixelSelection;
    private int _originalWidth;
    private int _originalHeight;
    private string? _qaSourceHashBefore;
    private string? _qaSourceHashAfter;

    public ImageEditorWindow(string sourcePath)
    {
        InitializeComponent();
        _sourcePath = Path.GetFullPath(sourcePath);
        Loaded += ImageEditorWindow_Loaded;
    }

    public string? LastSavedPath { get; private set; }
    internal int QaSuccessfulDropLoadCount { get; private set; }

    public event Action<string>? Saved;

    private async void ImageEditorWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await LoadSourceAsync(_sourcePath, initialLoad: true);
    }

    private async Task LoadSourceAsync(string sourcePath, bool initialLoad = false)
    {
        try
        {
            SetBusy(true, "正在加载本地图片…");
            var fullPath = Path.GetFullPath(sourcePath);
            var loaded = await Task.Run(() => ImageEditEngine.LoadFirstFrame(fullPath));
            _sourcePath = fullPath;
            _originalWidth = loaded.PixelWidth;
            _originalHeight = loaded.PixelHeight;
            _originalSnapshot = ImageEditEngine.EncodePng(loaded);
            _history.Clear();
            _history.Add(_originalSnapshot);
            _historyIndex = 0;
            _savedHistoryIndex = 0;
            _appliedOperations.Clear();
            LastSavedPath = null;
            ClearSelection();
            SetCurrentBitmap(loaded, "已载入，所有编辑默认另存，不覆盖原图");
            if (initialLoad) _ready.TrySetResult(true);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "无法打开图片编辑器", MessageBoxButton.OK, MessageBoxImage.Warning);
            if (initialLoad)
            {
                _ready.TrySetException(error);
                _allowClose = true;
                Close();
            }
        }
        finally
        {
            SetBusy(false);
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

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!_busy
            && e.Data.GetDataPresent(DataFormats.FileDrop)
            && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            var image = FileDropSelection.FirstImage(paths);
            if (image is not null
                && !string.Equals(image, _sourcePath, StringComparison.OrdinalIgnoreCase)
                && ConfirmReplaceFromDrop())
            {
                await LoadSourceAsync(image);
                if (string.Equals(_sourcePath, image, StringComparison.OrdinalIgnoreCase))
                {
                    QaSuccessfulDropLoadCount++;
                }
            }
        }
        e.Handled = true;
    }

    private bool ConfirmReplaceFromDrop()
    {
        if (!IsDirty) return true;
        var result = MessageBox.Show(
            this,
            "当前编辑结果尚未另存。是否先保存，再打开拖入的图片？\n\n原图始终不会被覆盖。",
            "打开拖入图片",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);
        if (result == MessageBoxResult.Cancel) return false;
        return result != MessageBoxResult.Yes || TrySaveAs();
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        LoadingOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.IsEnabled = !busy && _bitmap is not null;
        ResetButton.IsEnabled = !busy && _bitmap is not null;
        if (message is not null)
        {
            StatusText.Text = message;
        }

        UpdateHistoryButtons();
    }

    private void SetCurrentBitmap(BitmapSource bitmap, string status)
    {
        _bitmap = bitmap;
        EditorImage.Source = bitmap;
        ClearSelection();
        _updatingSizeFields = true;
        WidthTextBox.Text = bitmap.PixelWidth.ToString();
        HeightTextBox.Text = bitmap.PixelHeight.ToString();
        _updatingSizeFields = false;
        StatusText.Text = status;
        ImageInfoText.Text = $"{bitmap.PixelWidth} × {bitmap.PixelHeight} px · 本地处理";
        UpdateTitle();
        UpdateHistoryButtons();
    }

    private void CommitBitmap(BitmapSource bitmap, string operation)
    {
        if (_historyIndex + 1 < _history.Count)
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        }

        _history.Add(ImageEditEngine.EncodePng(bitmap));
        _historyIndex = _history.Count - 1;
        _appliedOperations.Add(operation);
        TrimHistory();
        SetCurrentBitmap(bitmap, $"已应用：{operation}");
    }

    private void TrimHistory()
    {
        while (_history.Count > 2
               && (_history.Count > MaximumHistoryStates || _history.Sum(state => (long)state.Length) > MaximumHistoryBytes))
        {
            _history.RemoveAt(0);
            _historyIndex--;
            if (_savedHistoryIndex == 0)
            {
                _savedHistoryIndex = -1;
            }
            else if (_savedHistoryIndex > 0)
            {
                _savedHistoryIndex--;
            }
        }
    }

    private async Task ApplyOperationAsync(
        Func<BitmapSource, BitmapSource> operation,
        string name,
        bool runInBackground = true)
    {
        if (_busy || _bitmap is null)
        {
            return;
        }

        try
        {
            SetBusy(true, $"正在本地处理：{name}…");
            var source = _bitmap;
            var result = runInBackground
                ? await Task.Run(() => operation(source))
                : operation(source);
            CommitBitmap(result, name);
        }
        catch (Exception error)
        {
            StatusText.Text = $"{name}失败：{error.Message}";
            MessageBox.Show(this, error.Message, $"{name}失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void UpdateHistoryButtons()
    {
        UndoButton.IsEnabled = !_busy && _historyIndex > 0;
        RedoButton.IsEnabled = !_busy && _historyIndex >= 0 && _historyIndex + 1 < _history.Count;
        ResetButton.IsEnabled = !_busy && _bitmap is not null;
        SaveButton.IsEnabled = !_busy && _bitmap is not null;
    }

    private void UpdateTitle()
    {
        var dirtyMarker = IsDirty ? " *" : string.Empty;
        TitleText.Text = $"{Path.GetFileName(_sourcePath)}{dirtyMarker}  ·  图片编辑";
        Title = $"{Path.GetFileName(_sourcePath)}{dirtyMarker} - LGC 图片编辑";
    }

    private bool IsDirty => _historyIndex != _savedHistoryIndex;

    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _historyIndex <= 0)
        {
            return;
        }

        _historyIndex--;
        SetCurrentBitmap(ImageEditEngine.DecodePng(_history[_historyIndex]), "已撤销上一步");
    }

    private void RedoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _historyIndex + 1 >= _history.Count)
        {
            return;
        }

        _historyIndex++;
        SetCurrentBitmap(ImageEditEngine.DecodePng(_history[_historyIndex]), "已重做下一步");
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_originalSnapshot is null)
        {
            return;
        }

        CommitBitmap(ImageEditEngine.DecodePng(_originalSnapshot), "恢复原图");
    }

    private async void RotateLeftButton_Click(object sender, RoutedEventArgs e) =>
        await ApplyOperationAsync(source => ImageEditEngine.Rotate90(source, clockwise: false), "向左旋转 90°");

    private async void RotateRightButton_Click(object sender, RoutedEventArgs e) =>
        await ApplyOperationAsync(source => ImageEditEngine.Rotate90(source, clockwise: true), "向右旋转 90°");

    private async void AutoDeskewButton_Click(object sender, RoutedEventArgs e) =>
        await ApplyOperationAsync(ImageEditEngine.AutoDeskew, "自动扶正");

    private async void ApplyStraightenButton_Click(object sender, RoutedEventArgs e)
    {
        var angle = StraightenAngleSlider.Value;
        if (Math.Abs(angle) < 0.01)
        {
            StatusText.Text = "请先选择非零扶正角度";
            return;
        }

        await ApplyOperationAsync(source => ImageEditEngine.Rotate(source, angle), $"扶正 {angle:+0.0;-0.0}°");
        StraightenAngleSlider.Value = 0;
    }

    private void StraightenAngleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (StraightenAngleText is not null)
        {
            StraightenAngleText.Text = $"{e.NewValue:+0.0;-0.0;0.0}°";
        }
    }

    private async void FlipHorizontalButton_Click(object sender, RoutedEventArgs e) =>
        await ApplyOperationAsync(source => ImageEditEngine.Flip(source, horizontal: true), "水平翻转");

    private async void FlipVerticalButton_Click(object sender, RoutedEventArgs e) =>
        await ApplyOperationAsync(source => ImageEditEngine.Flip(source, horizontal: false), "垂直翻转");

    private void BeginCropButton_Click(object sender, RoutedEventArgs e) => BeginSelection(SelectionMode.Crop);

    private void BeginMosaicButton_Click(object sender, RoutedEventArgs e) => BeginSelection(SelectionMode.Mosaic);

    private void BeginSelection(SelectionMode mode)
    {
        if (_bitmap is null || _busy)
        {
            return;
        }

        _selectionMode = mode;
        ClearSelection(resetMode: false);
        PreviewHost.Cursor = Cursors.Cross;
        SelectionHelpText.Text = mode == SelectionMode.Crop
            ? "在图片上拖出裁剪区域，然后点击“按选区裁剪”"
            : "在图片上拖出区域，然后选择马赛克块大小并应用";
        StatusText.Text = mode == SelectionMode.Crop ? "请拖出裁剪选区" : "请拖出马赛克选区";
    }

    private async void ApplyCropButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pixelSelection is not Int32Rect region)
        {
            return;
        }

        await ApplyOperationAsync(source => ImageEditEngine.Crop(source, region), "裁剪");
    }

    private async void ApplyMosaicButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pixelSelection is not Int32Rect region)
        {
            return;
        }

        var blockSize = (int)Math.Round(MosaicSizeSlider.Value);
        await ApplyOperationAsync(source => ImageEditEngine.Mosaic(source, region, blockSize), $"马赛克 {blockSize}px");
    }

    private async void ApplyResizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(WidthTextBox.Text, out var width) || !int.TryParse(HeightTextBox.Text, out var height))
        {
            MessageBox.Show(this, "请输入有效的整数宽度和高度。", "尺寸无效", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await ApplyOperationAsync(source => ImageEditEngine.Resize(source, width, height), $"调整尺寸到 {width}×{height}");
    }

    private void WidthTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_updatingSizeFields || LockRatioCheck?.IsChecked != true || _bitmap is null || !int.TryParse(WidthTextBox.Text, out var width) || width < 1)
        {
            return;
        }

        _updatingSizeFields = true;
        HeightTextBox.Text = Math.Max(1, (int)Math.Round(width * (_bitmap.PixelHeight / (double)_bitmap.PixelWidth))).ToString();
        _updatingSizeFields = false;
    }

    private void HeightTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_updatingSizeFields || LockRatioCheck?.IsChecked != true || _bitmap is null || !int.TryParse(HeightTextBox.Text, out var height) || height < 1)
        {
            return;
        }

        _updatingSizeFields = true;
        WidthTextBox.Text = Math.Max(1, (int)Math.Round(height * (_bitmap.PixelWidth / (double)_bitmap.PixelHeight))).ToString();
        _updatingSizeFields = false;
    }

    private async void AddTextButton_Click(object sender, RoutedEventArgs e) => await AddTextAsync(watermark: false);

    private async void AddWatermarkButton_Click(object sender, RoutedEventArgs e) => await AddTextAsync(watermark: true);

    private async Task AddTextAsync(bool watermark)
    {
        if (!double.TryParse(FontSizeTextBox.Text, out var fontSize))
        {
            MessageBox.Show(this, "请输入有效字号。", "字号无效", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var text = OverlayTextBox.Text;
        var color = TextColorCombo.SelectedIndex switch
        {
            1 => Colors.Black,
            2 => Color.FromRgb(22, 140, 227),
            3 => Color.FromRgb(224, 66, 66),
            _ => Colors.White
        };
        var placement = TextPositionCombo.SelectedIndex switch
        {
            0 => ImageTextPlacement.TopLeft,
            1 => ImageTextPlacement.TopRight,
            2 => ImageTextPlacement.Center,
            3 => ImageTextPlacement.BottomLeft,
            _ => ImageTextPlacement.BottomRight
        };
        var opacity = TextOpacitySlider.Value / 100d;
        await ApplyOperationAsync(
            source => ImageEditEngine.AddText(source, text, fontSize, color, opacity, placement, watermark),
            watermark ? "添加水印" : "添加文字",
            runInBackground: false);
    }

    private async Task ApplyFilterAsync(ImageEditFilter filter, string name) =>
        await ApplyOperationAsync(source => ImageEditEngine.ApplyFilter(source, filter), name);

    private async void GrayscaleButton_Click(object sender, RoutedEventArgs e) => await ApplyFilterAsync(ImageEditFilter.Grayscale, "灰度滤镜");
    private async void AutoContrastButton_Click(object sender, RoutedEventArgs e) => await ApplyFilterAsync(ImageEditFilter.AutoContrast, "自动对比");
    private async void WarmButton_Click(object sender, RoutedEventArgs e) => await ApplyFilterAsync(ImageEditFilter.Warm, "暖色滤镜");
    private async void CoolButton_Click(object sender, RoutedEventArgs e) => await ApplyFilterAsync(ImageEditFilter.Cool, "冷色滤镜");
    private async void InvertButton_Click(object sender, RoutedEventArgs e) => await ApplyFilterAsync(ImageEditFilter.Invert, "反相滤镜");
    private async void SharpenButton_Click(object sender, RoutedEventArgs e) => await ApplyFilterAsync(ImageEditFilter.Sharpen, "锐化");
    private async void BlurButton_Click(object sender, RoutedEventArgs e) => await ApplyFilterAsync(ImageEditFilter.SoftBlur, "柔化");

    private void PreviewHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_selectionMode == SelectionMode.None || _bitmap is null || _busy)
        {
            return;
        }

        var imageRect = GetDisplayedImageRect();
        var point = e.GetPosition(PreviewHost);
        if (!imageRect.Contains(point))
        {
            return;
        }

        _isSelecting = true;
        _selectionStart = ClampPointToRect(point, imageRect);
        _selectionEnd = _selectionStart;
        PreviewHost.CaptureMouse();
        UpdateSelectionVisual();
        e.Handled = true;
    }

    private void PreviewHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isSelecting)
        {
            return;
        }

        _selectionEnd = ClampPointToRect(e.GetPosition(PreviewHost), GetDisplayedImageRect());
        UpdateSelectionVisual();
    }

    private void PreviewHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isSelecting)
        {
            return;
        }

        _selectionEnd = ClampPointToRect(e.GetPosition(PreviewHost), GetDisplayedImageRect());
        _isSelecting = false;
        PreviewHost.ReleaseMouseCapture();
        UpdateSelectionVisual();
        UpdatePixelSelection();
        e.Handled = true;
    }

    private void PreviewHost_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_isSelecting && e.LeftButton != MouseButtonState.Pressed)
        {
            _isSelecting = false;
            PreviewHost.ReleaseMouseCapture();
            UpdatePixelSelection();
        }
    }

    private void PreviewHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_pixelSelection is Int32Rect region)
        {
            SetSelectionFromPixels(region);
        }
    }

    private Rect GetDisplayedImageRect()
    {
        if (_bitmap is null || PreviewHost.ActualWidth <= 0 || PreviewHost.ActualHeight <= 0)
        {
            return Rect.Empty;
        }

        var hostWidth = PreviewHost.ActualWidth;
        var hostHeight = PreviewHost.ActualHeight;
        var imageAspect = _bitmap.PixelWidth / (double)_bitmap.PixelHeight;
        var hostAspect = hostWidth / hostHeight;
        if (hostAspect > imageAspect)
        {
            var height = hostHeight;
            var width = height * imageAspect;
            return new Rect((hostWidth - width) / 2, 0, width, height);
        }

        var fittedWidth = hostWidth;
        var fittedHeight = fittedWidth / imageAspect;
        return new Rect(0, (hostHeight - fittedHeight) / 2, fittedWidth, fittedHeight);
    }

    private void UpdateSelectionVisual()
    {
        var left = Math.Min(_selectionStart.X, _selectionEnd.X);
        var top = Math.Min(_selectionStart.Y, _selectionEnd.Y);
        var width = Math.Abs(_selectionEnd.X - _selectionStart.X);
        var height = Math.Abs(_selectionEnd.Y - _selectionStart.Y);
        Canvas.SetLeft(SelectionRectangle, left);
        Canvas.SetTop(SelectionRectangle, top);
        SelectionRectangle.Width = width;
        SelectionRectangle.Height = height;
        SelectionRectangle.Visibility = width >= 2 && height >= 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdatePixelSelection()
    {
        if (_bitmap is null)
        {
            return;
        }

        var imageRect = GetDisplayedImageRect();
        var left = Math.Min(_selectionStart.X, _selectionEnd.X);
        var top = Math.Min(_selectionStart.Y, _selectionEnd.Y);
        var right = Math.Max(_selectionStart.X, _selectionEnd.X);
        var bottom = Math.Max(_selectionStart.Y, _selectionEnd.Y);
        var x = Math.Clamp((int)Math.Floor(((left - imageRect.Left) / imageRect.Width) * _bitmap.PixelWidth), 0, _bitmap.PixelWidth - 1);
        var y = Math.Clamp((int)Math.Floor(((top - imageRect.Top) / imageRect.Height) * _bitmap.PixelHeight), 0, _bitmap.PixelHeight - 1);
        var pixelRight = Math.Clamp((int)Math.Ceiling(((right - imageRect.Left) / imageRect.Width) * _bitmap.PixelWidth), x + 1, _bitmap.PixelWidth);
        var pixelBottom = Math.Clamp((int)Math.Ceiling(((bottom - imageRect.Top) / imageRect.Height) * _bitmap.PixelHeight), y + 1, _bitmap.PixelHeight);
        var region = new Int32Rect(x, y, pixelRight - x, pixelBottom - y);
        if (region.Width < 2 || region.Height < 2)
        {
            ClearSelection(resetMode: false);
            return;
        }

        _pixelSelection = region;
        SelectionPixelText.Text = $"X {region.X} · Y {region.Y} · {region.Width} × {region.Height} px";
        ApplyCropButton.IsEnabled = _selectionMode == SelectionMode.Crop;
        ApplyMosaicButton.IsEnabled = _selectionMode == SelectionMode.Mosaic;
    }

    private void SetSelectionFromPixels(Int32Rect region)
    {
        if (_bitmap is null)
        {
            return;
        }

        var imageRect = GetDisplayedImageRect();
        _selectionStart = new Point(
            imageRect.Left + (region.X / (double)_bitmap.PixelWidth * imageRect.Width),
            imageRect.Top + (region.Y / (double)_bitmap.PixelHeight * imageRect.Height));
        _selectionEnd = new Point(
            imageRect.Left + ((region.X + region.Width) / (double)_bitmap.PixelWidth * imageRect.Width),
            imageRect.Top + ((region.Y + region.Height) / (double)_bitmap.PixelHeight * imageRect.Height));
        UpdateSelectionVisual();
    }

    private void ClearSelection(bool resetMode = true)
    {
        _pixelSelection = null;
        _isSelecting = false;
        SelectionRectangle.Visibility = Visibility.Collapsed;
        SelectionPixelText.Text = "尚未选择";
        ApplyCropButton.IsEnabled = false;
        ApplyMosaicButton.IsEnabled = false;
        if (resetMode)
        {
            _selectionMode = SelectionMode.None;
            PreviewHost.Cursor = Cursors.Arrow;
            SelectionHelpText.Text = "点击左侧工具，然后在图片上拖出选区";
        }
    }

    private static Point ClampPointToRect(Point point, Rect rect) => new(
        Math.Clamp(point.X, rect.Left, rect.Right),
        Math.Clamp(point.Y, rect.Top, rect.Bottom));

    private bool TrySaveAs()
    {
        if (_bitmap is null)
        {
            return false;
        }

        var extension = Path.GetExtension(_sourcePath).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".avif" or ".bmp" or ".tif" or ".tiff"))
        {
            extension = ".png";
        }

        var dialog = new SaveFileDialog
        {
            Title = "另存编辑结果（保留原图）",
            InitialDirectory = Path.GetDirectoryName(_sourcePath),
            FileName = $"{Path.GetFileNameWithoutExtension(_sourcePath)}_编辑{extension}",
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true,
            Filter = "PNG 图片|*.png|JPEG 图片|*.jpg;*.jpeg;*.jpe;*.jfif|GIF 图片|*.gif|WebP 图片|*.webp|AVIF 图片|*.avif|BMP 图片|*.bmp;*.dib|TIFF 图片|*.tif;*.tiff"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return false;
        }

        var destination = Path.GetFullPath(dialog.FileName);
        if (string.Equals(destination, _sourcePath, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "编辑器默认保护原图，请选择不同的文件名。", "保留原图", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        try
        {
            SaveToPath(destination);
            return true;
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = $"保存失败：{error.Message}";
            return false;
        }
    }

    private void SaveToPath(string path)
    {
        if (_bitmap is null)
        {
            throw new InvalidOperationException("尚未载入图片。");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ImageEditEngine.Save(_bitmap, path, (int)Math.Round(QualitySlider.Value));
        LastSavedPath = path;
        _savedHistoryIndex = _historyIndex;
        UpdateTitle();
        StatusText.Text = $"已另存：{path}";
        Saved?.Invoke(path);
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e) => TrySaveAs();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose || !IsDirty)
        {
            return;
        }

        var result = MessageBox.Show(
            this,
            "编辑结果尚未另存。是否先保存？\n\n原图始终不会被覆盖。",
            "保存编辑结果",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);
        if (result == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
            return;
        }

        if (result == MessageBoxResult.Yes && !TrySaveAs())
        {
            e.Cancel = true;
            return;
        }

        _allowClose = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Z)
        {
            UndoButton_Click(sender, e);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Y)
        {
            RedoButton_Click(sender, e);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
                 && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
                 && e.Key == Key.S)
        {
            TrySaveAs();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _selectionMode != SelectionMode.None)
        {
            ClearSelection();
            StatusText.Text = "已取消选区工具";
            e.Handled = true;
        }
    }

    private void MosaicSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MosaicSizeText is not null)
        {
            MosaicSizeText.Text = $"{Math.Round(e.NewValue):0} px";
        }
    }

    private void TextOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TextOpacityText is not null)
        {
            TextOpacityText.Text = $"{Math.Round(e.NewValue):0}%";
        }
    }

    private void QualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QualityText is not null)
        {
            QualityText.Text = $"{Math.Round(e.NewValue):0}";
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    public async Task PrepareQaAsync() => await _ready.Task;

    public async Task RunQaScenarioAsync(string exportPath)
    {
        await PrepareQaAsync();
        if (_bitmap is null)
        {
            throw new InvalidOperationException("图片编辑器没有载入图片。");
        }

        _qaSourceHashBefore = ComputeFileSha256(_sourcePath);
        RunEngineCoverageChecks();
        var crop = new Int32Rect(
            Math.Max(0, _bitmap.PixelWidth / 16),
            Math.Max(0, _bitmap.PixelHeight / 16),
            Math.Max(2, _bitmap.PixelWidth * 7 / 8),
            Math.Max(2, _bitmap.PixelHeight * 7 / 8));
        await ApplyOperationAsync(source => ImageEditEngine.Crop(source, crop), "QA 裁剪");
        await ApplyOperationAsync(source => ImageEditEngine.Rotate(source, 1.5), "QA 小角度扶正 1.5°");
        await ApplyOperationAsync(source => ImageEditEngine.Resize(source, 960, 540), "QA 调整尺寸 960×540");
        await ApplyOperationAsync(source => ImageEditEngine.ApplyFilter(source, ImageEditFilter.AutoContrast), "QA 自动对比");
        await ApplyOperationAsync(source => ImageEditEngine.Mosaic(source, new Int32Rect(70, 70, 220, 130), 18), "QA 马赛克");
        await ApplyOperationAsync(
            source => ImageEditEngine.AddText(source, "LGC 本地编辑", 42, Colors.White, 0.82, ImageTextPlacement.BottomRight, watermark: true),
            "QA 水印",
            runInBackground: false);
        if (_historyIndex <= 0)
        {
            throw new InvalidOperationException("编辑历史没有记录操作。");
        }

        var currentIndex = _historyIndex;
        UndoButton_Click(this, new RoutedEventArgs());
        RedoButton_Click(this, new RoutedEventArgs());
        if (_historyIndex != currentIndex)
        {
            throw new InvalidOperationException("撤销/重做没有恢复到预期状态。");
        }

        SaveToPath(exportPath);
        _qaExports.Clear();
        var exportRoot = Path.Combine(Path.GetDirectoryName(exportPath)!, "export_matrix");
        Directory.CreateDirectory(exportRoot);
        foreach (var extension in new[] { ".png", ".jpg", ".gif", ".webp", ".avif", ".bmp", ".tiff" })
        {
            var matrixPath = Path.Combine(exportRoot, $"edited_result{extension}");
            ImageEditEngine.Save(_bitmap, matrixPath, 92);
            var reopened = ImageEditEngine.LoadFirstFrame(matrixPath);
            if (reopened.PixelWidth != _bitmap.PixelWidth || reopened.PixelHeight != _bitmap.PixelHeight)
            {
                throw new InvalidOperationException($"{extension} 导出后重新打开的尺寸不正确。");
            }

            _qaExports.Add(new ImageEditorQaExport(
                matrixPath,
                reopened.PixelWidth,
                reopened.PixelHeight,
                new FileInfo(matrixPath).Length,
                ComputeFileSha256(matrixPath)));
        }

        _qaSourceHashAfter = ComputeFileSha256(_sourcePath);
        BeginSelection(SelectionMode.Mosaic);
        _pixelSelection = new Int32Rect(360, 150, 260, 150);
        SetSelectionFromPixels(_pixelSelection.Value);
        UpdatePixelSelectionFromExisting();
        StatusText.Text = "QA：裁剪、扶正、缩放、滤镜、马赛克、水印、撤销/重做和导出均完成";
    }

    private void UpdatePixelSelectionFromExisting()
    {
        if (_pixelSelection is not Int32Rect region)
        {
            return;
        }

        SelectionPixelText.Text = $"X {region.X} · Y {region.Y} · {region.Width} × {region.Height} px";
        ApplyCropButton.IsEnabled = _selectionMode == SelectionMode.Crop;
        ApplyMosaicButton.IsEnabled = _selectionMode == SelectionMode.Mosaic;
    }

    public void WriteQaReport(string outputPath)
    {
        if (_bitmap is null || LastSavedPath is null)
        {
            throw new InvalidOperationException("编辑器 QA 尚未完成。");
        }

        var report = new
        {
            status = "passed",
            sourcePath = _sourcePath,
            sourcePreserved = File.Exists(_sourcePath)
                && !string.Equals(_sourcePath, LastSavedPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_qaSourceHashBefore, _qaSourceHashAfter, StringComparison.Ordinal),
            sourceSha256Before = _qaSourceHashBefore,
            sourceSha256After = _qaSourceHashAfter,
            originalWidth = _originalWidth,
            originalHeight = _originalHeight,
            outputWidth = _bitmap.PixelWidth,
            outputHeight = _bitmap.PixelHeight,
            historyStateCount = _history.Count,
            historyIndex = _historyIndex,
            undoAvailable = UndoButton.IsEnabled,
            redoRestored = _historyIndex == _history.Count - 1,
            selectedRegion = _pixelSelection is Int32Rect region
                ? new { region.X, region.Y, region.Width, region.Height }
                : null,
            operations = _appliedOperations.ToArray(),
            engineChecks = _qaEngineChecks.ToArray(),
            exportedPath = LastSavedPath,
            exportedExists = File.Exists(LastSavedPath),
            exportedBytes = File.Exists(LastSavedPath) ? new FileInfo(LastSavedPath).Length : 0,
            exportMatrix = _qaExports.Select(item => new
            {
                item.Path,
                item.Width,
                item.Height,
                item.Bytes,
                item.Sha256
            }).ToArray(),
            offline = true,
            supportedExports = new[] { "PNG", "JPG", "WebP", "AVIF", "BMP", "TIFF" }
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private void RunEngineCoverageChecks()
    {
        if (_originalSnapshot is null)
        {
            throw new InvalidOperationException("缺少编辑器原图快照。");
        }

        _qaEngineChecks.Clear();
        var original = ImageEditEngine.DecodePng(_originalSnapshot);
        var sample = ImageEditEngine.Resize(original, 320, 180);
        if (sample.PixelWidth != 320 || sample.PixelHeight != 180)
        {
            throw new InvalidOperationException("缩放引擎尺寸检查失败。");
        }
        _qaEngineChecks.Add("resize");

        var left = ImageEditEngine.Rotate90(sample, clockwise: false);
        var right = ImageEditEngine.Rotate90(sample, clockwise: true);
        if (left.PixelWidth != 180 || left.PixelHeight != 320 || right.PixelWidth != 180 || right.PixelHeight != 320)
        {
            throw new InvalidOperationException("旋转引擎尺寸检查失败。");
        }
        _qaEngineChecks.Add("rotate-left");
        _qaEngineChecks.Add("rotate-right");

        var straightened = ImageEditEngine.Rotate(sample, 2.5);
        if (straightened.PixelWidth <= sample.PixelWidth || straightened.PixelHeight <= sample.PixelHeight)
        {
            throw new InvalidOperationException("小角度扶正没有生成完整扩展画布。");
        }
        _qaEngineChecks.Add("straighten-angle");

        var autoDeskewed = ImageEditEngine.AutoDeskew(sample);
        if (autoDeskewed.PixelWidth < 2 || autoDeskewed.PixelHeight < 2)
        {
            throw new InvalidOperationException("自动扶正输出无效。");
        }
        _qaEngineChecks.Add("auto-deskew");

        var sampleHash = ComputeBitmapSha256(sample);
        var horizontalRoundTrip = ImageEditEngine.Flip(ImageEditEngine.Flip(sample, horizontal: true), horizontal: true);
        var verticalRoundTrip = ImageEditEngine.Flip(ImageEditEngine.Flip(sample, horizontal: false), horizontal: false);
        if (!string.Equals(sampleHash, ComputeBitmapSha256(horizontalRoundTrip), StringComparison.Ordinal)
            || !string.Equals(sampleHash, ComputeBitmapSha256(verticalRoundTrip), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("翻转往返检查失败。");
        }
        _qaEngineChecks.Add("flip-horizontal-roundtrip");
        _qaEngineChecks.Add("flip-vertical-roundtrip");

        var cropped = ImageEditEngine.Crop(sample, new Int32Rect(20, 20, 200, 100));
        if (cropped.PixelWidth != 200 || cropped.PixelHeight != 100)
        {
            throw new InvalidOperationException("裁剪引擎尺寸检查失败。");
        }
        _qaEngineChecks.Add("crop");

        var mosaic = ImageEditEngine.Mosaic(sample, new Int32Rect(40, 30, 120, 80), 12);
        if (mosaic.PixelWidth != sample.PixelWidth || mosaic.PixelHeight != sample.PixelHeight)
        {
            throw new InvalidOperationException("马赛克引擎尺寸检查失败。");
        }
        _qaEngineChecks.Add("mosaic");

        foreach (var filter in Enum.GetValues<ImageEditFilter>())
        {
            var filtered = ImageEditEngine.ApplyFilter(sample, filter);
            if (filtered.PixelWidth != sample.PixelWidth || filtered.PixelHeight != sample.PixelHeight)
            {
                throw new InvalidOperationException($"{filter} 滤镜尺寸检查失败。");
            }
            _qaEngineChecks.Add($"filter-{filter}");
        }

        var text = ImageEditEngine.AddText(sample, "本地文字", 24, Colors.White, 0.9, ImageTextPlacement.Center, watermark: false);
        var watermark = ImageEditEngine.AddText(sample, "本地水印", 24, Colors.White, 0.7, ImageTextPlacement.BottomRight, watermark: true);
        if (string.Equals(sampleHash, ComputeBitmapSha256(text), StringComparison.Ordinal)
            || string.Equals(sampleHash, ComputeBitmapSha256(watermark), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("文字或水印没有改变输出图片。");
        }
        _qaEngineChecks.Add("text");
        _qaEngineChecks.Add("watermark");
    }

    private static string ComputeBitmapSha256(BitmapSource bitmap) =>
        Convert.ToHexString(SHA256.HashData(ImageEditEngine.EncodePng(bitmap))).ToLowerInvariant();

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
}

internal sealed record ImageEditorQaExport(string Path, int Width, int Height, long Bytes, string Sha256);
