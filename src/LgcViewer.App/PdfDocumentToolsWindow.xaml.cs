using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using LgcViewer.Core;
using LgcViewer.Pdf;
using Microsoft.Win32;
using IOPath = System.IO.Path;

namespace LgcViewer.App;

public partial class PdfDocumentToolsWindow : Window
{
    private readonly PdfPreviewRenderer _renderer = new();
    private readonly PdfDocumentToolService _service = new();
    private readonly ObservableCollection<PdfToolPageItem> _pages = [];
    private readonly ObservableCollection<PdfMarkupViewItem> _markups = [];
    private readonly Dictionary<(int PageNumber, int AnnotationIndex), PdfExistingAnnotation> _existingAnnotations = [];
    private readonly ObservableCollection<PdfTextEditViewItem> _textEdits = [];
    private readonly string? _startupPath;
    private readonly string? _startupPassword;
    private Task _initializationTask = Task.CompletedTask;
    private Task _renderTask = Task.CompletedTask;
    private CancellationTokenSource? _renderCancellation;
    private string? _inputPath;
    private BitmapSource? _currentBitmap;
    private int _currentPageIndex = -1;
    private bool _busy;
    private bool _qaMode;
    private object? _qaReport;
    private Point? _dragStart;
    private Rectangle? _draftRectangle;
    private Polyline? _draftPolyline;
    private readonly List<Point> _freehandPoints = [];

    public PdfDocumentToolsWindow(string? startupPath = null, string? startupPassword = null)
    {
        InitializeComponent();
        _startupPath = startupPath;
        _startupPassword = startupPassword;
        PasswordInput.Password = startupPassword ?? string.Empty;
        PageList.ItemsSource = _pages;
        MarkupList.ItemsSource = _markups;
        TextEditList.ItemsSource = _textEdits;
        Loaded += PdfDocumentToolsWindow_Loaded;
        Closed += (_, _) => _renderCancellation?.Cancel();
        UpdateState();
    }

    private async void PdfDocumentToolsWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_startupPath) && File.Exists(_startupPath))
        {
            _initializationTask = LoadInputAsync(_startupPath, _startupPassword);
            await _initializationTask;
        }
    }

    private async void OpenPdfButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开需要批注或压缩的 PDF",
            Filter = "PDF 文件|*.pdf|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            await LoadInputAsync(dialog.FileName, PasswordInput.Password);
        }
    }

    private async void UnlockButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inputPath is not null)
        {
            await LoadInputAsync(_inputPath, PasswordInput.Password);
        }
        else if (!string.IsNullOrWhiteSpace(_startupPath))
        {
            await LoadInputAsync(_startupPath, PasswordInput.Password);
        }
    }

    private async Task LoadInputAsync(string path, string? password)
    {
        var fullPath = IOPath.GetFullPath(path);
        SetBusy(true, "正在读取 PDF…");
        try
        {
            var loaded = await Task.Run(() => (
                PageCount: _renderer.GetPageCount(fullPath, password),
                ExistingAnnotations: _service.ReadEditableAnnotations(fullPath, password)));
            var pageCount = loaded.PageCount;
            if (pageCount <= 0)
            {
                throw new InvalidDataException("PDF 不包含可处理页面。");
            }

            _inputPath = fullPath;
            PasswordInput.Password = password ?? string.Empty;
            _pages.Clear();
            _markups.Clear();
            _existingAnnotations.Clear();
            _textEdits.Clear();
            for (var index = 0; index < pageCount; index++)
            {
                _pages.Add(new PdfToolPageItem(index + 1));
            }
            foreach (var annotation in loaded.ExistingAnnotations)
            {
                _existingAnnotations[(annotation.PageNumber, annotation.AnnotationIndex)] = annotation;
                _markups.Add(new PdfMarkupViewItem(annotation.Markup, annotation));
            }
            UpdateMarkupCounts();
            InputNameText.Text = IOPath.GetFileName(fullPath);
            InputNameText.ToolTip = fullPath;
            InputInfoText.Text = $"{pageCount} 页 · {FormatBytes(new FileInfo(fullPath).Length)}";
            Title = $"{IOPath.GetFileName(fullPath)} - PDF 内容编辑、批注与压缩 - LGC 看图";
            EmptyState.Visibility = Visibility.Collapsed;
            PageList.SelectedIndex = 0;
            await RenderPageAsync(0);
            StatusText.Text = loaded.ExistingAnnotations.Count > 0
                ? $"已载入 {IOPath.GetFileName(fullPath)} · 发现 {loaded.ExistingAnnotations.Count} 项可编辑已有批注"
                : $"已载入 {IOPath.GetFileName(fullPath)} · 可在页面上拖动添加批注";
        }
        catch (Exception error)
        {
            ShowError("PDF 打开失败", error);
        }
        finally
        {
            SetBusy(false);
            UpdateState();
        }
    }

    private async void PageList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PageList.SelectedItem is not PdfToolPageItem item || _busy)
        {
            return;
        }
        await RenderPageAsync(item.PageNumber - 1);
    }

    private async void PreviousButton_Click(object sender, RoutedEventArgs e) => await NavigateAsync(-1);
    private async void NextButton_Click(object sender, RoutedEventArgs e) => await NavigateAsync(1);

    private async Task NavigateAsync(int delta)
    {
        if (_pages.Count == 0) return;
        var target = Math.Clamp(_currentPageIndex + delta, 0, _pages.Count - 1);
        PageList.SelectedIndex = target;
        PageList.ScrollIntoView(PageList.SelectedItem);
        await RenderPageAsync(target);
    }

    private async Task RenderPageAsync(int pageIndex)
    {
        if (_inputPath is null || pageIndex < 0 || pageIndex >= _pages.Count)
        {
            return;
        }
        _renderCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _renderCancellation = cancellation;
        _currentPageIndex = pageIndex;
        SetBusy(true, $"正在渲染第 {pageIndex + 1} 页…");
        try
        {
            var password = PasswordInput.Password;
            var rendered = await Task.Run(
                () => _renderer.Render(_inputPath, pageIndex, 1250, 1600, password),
                cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            _currentBitmap = CreateBitmap(rendered);
            PageImage.Source = _currentBitmap;
            PageTitleText.Text = $"第 {pageIndex + 1} / {_pages.Count} 页 · 拖动创建批注";
            await Dispatcher.InvokeAsync(RenderMarkupOverlay, DispatcherPriority.Loaded);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error)
        {
            ShowError("页面渲染失败", error);
        }
        finally
        {
            if (ReferenceEquals(_renderCancellation, cancellation))
            {
                SetBusy(false);
                UpdateState();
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

    private void PreviewHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_busy || _inputPath is null || _currentBitmap is null || _currentPageIndex < 0)
        {
            return;
        }
        var content = GetImageContentRect();
        var point = e.GetPosition(OverlayCanvas);
        if (content.IsEmpty || !content.Contains(point))
        {
            return;
        }
        _dragStart = point;
        var color = GetSelectedColor();
        if (GetSelectedMarkupKind() == PdfMarkupKind.Freehand)
        {
            _freehandPoints.Clear();
            _freehandPoints.Add(point);
            _draftPolyline = new Polyline
            {
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 2.5,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };
            _draftPolyline.Points.Add(point);
            OverlayCanvas.Children.Add(_draftPolyline);
        }
        else
        {
            _draftRectangle = new Rectangle
            {
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 2,
                Fill = new SolidColorBrush(Color.FromArgb(45, color.R, color.G, color.B)),
                IsHitTestVisible = false
            };
            OverlayCanvas.Children.Add(_draftRectangle);
            Canvas.SetLeft(_draftRectangle, point.X);
            Canvas.SetTop(_draftRectangle, point.Y);
        }
        PreviewHost.CaptureMouse();
        e.Handled = true;
    }

    private void PreviewHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        var content = GetImageContentRect();
        var point = ClampToRect(e.GetPosition(OverlayCanvas), content);
        if (_draftPolyline is not null)
        {
            if (_freehandPoints.Count == 0 || (point - _freehandPoints[^1]).Length >= 2)
            {
                _freehandPoints.Add(point);
                _draftPolyline.Points.Add(point);
            }
        }
        else if (_draftRectangle is not null)
        {
            UpdateDraftRectangle(_dragStart.Value, point);
        }
        e.Handled = true;
    }

    private void PreviewHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart is null || (_draftRectangle is null && _draftPolyline is null))
        {
            return;
        }
        var content = GetImageContentRect();
        var end = ClampToRect(e.GetPosition(OverlayCanvas), content);
        if (_draftPolyline is not null
            && (_freehandPoints.Count == 0 || (end - _freehandPoints[^1]).Length >= 1))
        {
            _freehandPoints.Add(end);
        }
        var points = _freehandPoints.ToArray();
        var start = _dragStart.Value;
        var x = _draftPolyline is null ? Math.Min(start.X, end.X) : points.Min(point => point.X);
        var y = _draftPolyline is null ? Math.Min(start.Y, end.Y) : points.Min(point => point.Y);
        var width = _draftPolyline is null ? Math.Abs(end.X - start.X) : points.Max(point => point.X) - x;
        var height = _draftPolyline is null ? Math.Abs(end.Y - start.Y) : points.Max(point => point.Y) - y;
        if (_draftPolyline is not null)
        {
            var padding = 3d;
            x = Math.Max(content.Left, x - padding);
            y = Math.Max(content.Top, y - padding);
            width = Math.Min(content.Right - x, Math.Max(8, width + padding * 2));
            height = Math.Min(content.Bottom - y, Math.Max(8, height + padding * 2));
        }
        var pathData = _draftPolyline is null || width <= 0 || height <= 0
            ? string.Empty
            : string.Join(';', points.Select(point => string.Create(
                CultureInfo.InvariantCulture,
                $"{Math.Clamp((point.X - x) / width, 0, 1):0.####},{Math.Clamp((point.Y - y) / height, 0, 1):0.####}")));
        FinishDraft();
        if (width < 8 || height < 8 || content.Width <= 0 || content.Height <= 0)
        {
            StatusText.Text = "批注区域太小，请重新拖动。";
            return;
        }

        try
        {
            var markup = new PdfMarkup(
                _currentPageIndex + 1,
                GetSelectedMarkupKind(),
                (x - content.X) / content.Width,
                (y - content.Y) / content.Height,
                width / content.Width,
                height / content.Height,
                AnnotationText.Text,
                GetSelectedColorHex(),
                OpacitySlider.Value / 100.0,
                2,
                ParseDouble(FontSizeText.Text, 14),
                AssetPathText.Text,
                LinkTargetText.Text,
                pathData);
            markup = PdfDocumentToolService.NormalizeMarkup(markup, _pages.Count);
            _markups.Add(new PdfMarkupViewItem(markup));
            UpdateMarkupCounts();
            RenderMarkupOverlay();
            StatusText.Text = $"已在第 {markup.PageNumber} 页添加{KindLabel(markup.Kind)}";
        }
        catch (Exception error)
        {
            ShowError("无法添加 PDF 内容", error);
        }
        e.Handled = true;
    }

    private void PreviewHost_LostMouseCapture(object sender, MouseEventArgs e) => FinishDraft();

    private void UpdateDraftRectangle(Point start, Point end)
    {
        if (_draftRectangle is null) return;
        var x = Math.Min(start.X, end.X);
        var y = Math.Min(start.Y, end.Y);
        _draftRectangle.Width = Math.Abs(end.X - start.X);
        _draftRectangle.Height = Math.Abs(end.Y - start.Y);
        Canvas.SetLeft(_draftRectangle, x);
        Canvas.SetTop(_draftRectangle, y);
    }

    private void FinishDraft()
    {
        if (_draftRectangle is not null)
        {
            OverlayCanvas.Children.Remove(_draftRectangle);
        }
        if (_draftPolyline is not null)
        {
            OverlayCanvas.Children.Remove(_draftPolyline);
        }
        _draftRectangle = null;
        _draftPolyline = null;
        _freehandPoints.Clear();
        _dragStart = null;
        if (PreviewHost.IsMouseCaptured)
        {
            PreviewHost.ReleaseMouseCapture();
        }
    }

    private void PreviewHost_SizeChanged(object sender, SizeChangedEventArgs e) => RenderMarkupOverlay();

    private void RenderMarkupOverlay()
    {
        if (OverlayCanvas is null) return;
        OverlayCanvas.Children.Clear();
        _draftRectangle = null;
        var content = GetImageContentRect();
        if (content.IsEmpty || _currentPageIndex < 0) return;
        foreach (var item in _markups.Where(item => item.Markup.PageNumber == _currentPageIndex + 1))
        {
            var markup = item.Markup;
            var rect = new Rect(
                content.X + markup.XRatio * content.Width,
                content.Y + markup.YRatio * content.Height,
                markup.WidthRatio * content.Width,
                markup.HeightRatio * content.Height);
            var color = ParseColor(markup.ColorHex);
            FrameworkElement element = item.IsExisting
                ? new Rectangle
                {
                    Stroke = item == MarkupList.SelectedItem ? Brushes.DodgerBlue : Brushes.SlateGray,
                    StrokeThickness = item == MarkupList.SelectedItem ? 2 : 1,
                    StrokeDashArray = new DoubleCollection([5, 3]),
                    Fill = Brushes.Transparent,
                    IsHitTestVisible = false
                }
                : markup.Kind switch
            {
                PdfMarkupKind.Highlight => new Rectangle
                {
                    Fill = new SolidColorBrush(Color.FromArgb((byte)(markup.Opacity * 255), color.R, color.G, color.B)),
                    IsHitTestVisible = false
                },
                PdfMarkupKind.Underline => CreateLineOverlay(markup, color, VerticalAlignment.Bottom),
                PdfMarkupKind.Strikeout => CreateLineOverlay(markup, color, VerticalAlignment.Center),
                PdfMarkupKind.Squiggly => CreateSquigglyOverlay(markup, color, rect),
                PdfMarkupKind.Freehand => CreateFreehandOverlay(markup, color, rect),
                PdfMarkupKind.Rectangle => new Rectangle
                {
                    Stroke = new SolidColorBrush(Color.FromArgb((byte)(markup.Opacity * 255), color.R, color.G, color.B)),
                    StrokeThickness = Math.Max(1, markup.StrokeWidth),
                    IsHitTestVisible = false
                },
                PdfMarkupKind.Text => CreateTextOverlay(markup, color),
                PdfMarkupKind.Note => CreateNoteOverlay(markup, color, rect),
                PdfMarkupKind.Stamp => CreateStampOverlay(markup, color),
                PdfMarkupKind.Whiteout => new Border
                {
                    Background = Brushes.White,
                    BorderBrush = Brushes.LightGray,
                    BorderThickness = new Thickness(1),
                    IsHitTestVisible = false
                },
                PdfMarkupKind.ContentText => CreateContentTextOverlay(markup, color),
                PdfMarkupKind.Image => CreateImageOverlay(markup),
                PdfMarkupKind.Link => CreateLinkOverlay(markup, color),
                _ => throw new ArgumentOutOfRangeException()
            };
            element.Width = rect.Width;
            element.Height = rect.Height;
            element.ToolTip = item.Tooltip;
            Canvas.SetLeft(element, rect.X);
            Canvas.SetTop(element, rect.Y);
            OverlayCanvas.Children.Add(element);
        }
    }

    private async void MarkupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupList.SelectedItem is not PdfMarkupViewItem item)
        {
            MarkupKindCombo.IsEnabled = true;
            return;
        }
        var markup = item.Markup;
        SelectComboByTag(MarkupKindCombo, markup.Kind.ToString());
        SelectComboByTag(ColorCombo, markup.ColorHex);
        MarkupKindCombo.IsEnabled = !item.IsExisting;
        AnnotationText.Text = markup.Text;
        OpacitySlider.Value = Math.Clamp(markup.Opacity * 100, OpacitySlider.Minimum, OpacitySlider.Maximum);
        FontSizeText.Text = markup.FontSize.ToString("0.##", CultureInfo.InvariantCulture);
        AssetPathText.Text = markup.AssetPath;
        LinkTargetText.Text = markup.LinkTarget;
        MarkupXText.Text = (markup.XRatio * 100).ToString("0.##", CultureInfo.InvariantCulture);
        MarkupYText.Text = (markup.YRatio * 100).ToString("0.##", CultureInfo.InvariantCulture);
        MarkupWidthText.Text = (markup.WidthRatio * 100).ToString("0.##", CultureInfo.InvariantCulture);
        MarkupHeightText.Text = (markup.HeightRatio * 100).ToString("0.##", CultureInfo.InvariantCulture);
        if (_currentPageIndex != markup.PageNumber - 1)
        {
            PageList.SelectedIndex = markup.PageNumber - 1;
            await RenderPageAsync(markup.PageNumber - 1);
        }
        RenderMarkupOverlay();
        StatusText.Text = item.IsExisting ? "已选中已有批注；修改后使用保留矢量导出" : "已选中新添加的批注";
    }

    private void ApplyMarkupEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (MarkupList.SelectedItem is not PdfMarkupViewItem item)
        {
            return;
        }
        try
        {
            var original = item.Markup;
            var kind = item.IsExisting ? original.Kind : GetSelectedMarkupKind();
            var updated = original with
            {
                Kind = kind,
                XRatio = ParsePercent(MarkupXText.Text),
                YRatio = ParsePercent(MarkupYText.Text),
                WidthRatio = ParsePercent(MarkupWidthText.Text),
                HeightRatio = ParsePercent(MarkupHeightText.Text),
                Text = AnnotationText.Text,
                ColorHex = GetSelectedColorHex(),
                Opacity = OpacitySlider.Value / 100,
                FontSize = ParseDouble(FontSizeText.Text, original.FontSize),
                AssetPath = AssetPathText.Text,
                LinkTarget = LinkTargetText.Text
            };
            updated = PdfDocumentToolService.NormalizeMarkup(updated, _pages.Count);
            item.Update(updated);
            if (item.IsExisting)
            {
                CompressionModeCombo.SelectedIndex = 0;
            }
            UpdateMarkupCounts();
            RenderMarkupOverlay();
            StatusText.Text = item.IsExisting ? "已有批注修改已记录，导出后写回 PDF" : "批注修改已应用";
        }
        catch (Exception error)
        {
            ShowError("无法修改批注", error);
        }
    }

    private static FrameworkElement CreateLineOverlay(PdfMarkup markup, Color color, VerticalAlignment alignment) => new Grid
    {
        IsHitTestVisible = false,
        Children =
        {
            new Border
            {
                Height = Math.Max(1, markup.StrokeWidth),
                Background = new SolidColorBrush(Color.FromArgb((byte)(markup.Opacity * 255), color.R, color.G, color.B)),
                VerticalAlignment = alignment
            }
        }
    };

    private static FrameworkElement CreateSquigglyOverlay(PdfMarkup markup, Color color, Rect rect)
    {
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(Color.FromArgb((byte)(markup.Opacity * 255), color.R, color.G, color.B)),
            StrokeThickness = Math.Max(1, markup.StrokeWidth),
            IsHitTestVisible = false
        };
        var amplitude = Math.Max(2, markup.StrokeWidth * 1.2);
        var step = Math.Max(5, markup.StrokeWidth * 3);
        var y = Math.Max(amplitude, rect.Height - amplitude - 1);
        for (var x = 0d; x <= rect.Width + 0.01; x += step)
        {
            line.Points.Add(new Point(x, y - (line.Points.Count % 2 == 0 ? 0 : amplitude)));
        }
        return line;
    }

    private static FrameworkElement CreateFreehandOverlay(PdfMarkup markup, Color color, Rect rect)
    {
        var line = new Polyline
        {
            Stroke = new SolidColorBrush(Color.FromArgb((byte)(markup.Opacity * 255), color.R, color.G, color.B)),
            StrokeThickness = Math.Max(1, markup.StrokeWidth),
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        };
        foreach (var point in PdfDocumentToolService.ParseNormalizedPath(markup.PathData))
        {
            line.Points.Add(new Point(point.X * rect.Width, point.Y * rect.Height));
        }
        return line;
    }

    private static FrameworkElement CreateStampOverlay(PdfMarkup markup, Color color) => new Border
    {
        BorderBrush = new SolidColorBrush(Color.FromArgb((byte)(markup.Opacity * 255), color.R, color.G, color.B)),
        BorderThickness = new Thickness(Math.Max(2, markup.StrokeWidth)),
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(4),
        IsHitTestVisible = false,
        Child = new TextBlock
        {
            Text = markup.Text,
            FontSize = Math.Max(10, markup.FontSize),
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        }
    };

    private static FrameworkElement CreateContentTextOverlay(PdfMarkup markup, Color color) => new TextBlock
    {
        Text = markup.Text,
        FontSize = Math.Max(8, markup.FontSize),
        Foreground = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
        TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        IsHitTestVisible = false
    };

    private static FrameworkElement CreateLinkOverlay(PdfMarkup markup, Color color) => new TextBlock
    {
        Text = string.IsNullOrWhiteSpace(markup.Text) ? markup.LinkTarget : markup.Text,
        FontSize = Math.Max(8, markup.FontSize),
        Foreground = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
        TextDecorations = TextDecorations.Underline,
        TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        IsHitTestVisible = false
    };

    private static FrameworkElement CreateImageOverlay(PdfMarkup markup)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(markup.AssetPath, UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();
        return new Image
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false
        };
    }

    private static FrameworkElement CreateTextOverlay(PdfMarkup markup, Color color) => new Border
    {
        Background = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)),
        BorderBrush = new SolidColorBrush(Color.FromArgb((byte)(markup.Opacity * 255), color.R, color.G, color.B)),
        BorderThickness = new Thickness(Math.Max(1, markup.StrokeWidth)),
        CornerRadius = new CornerRadius(3),
        Padding = new Thickness(4),
        IsHitTestVisible = false,
        Child = new TextBlock
        {
            Text = markup.Text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = Math.Max(8, markup.FontSize),
            Foreground = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
            TextTrimming = TextTrimming.CharacterEllipsis
        }
    };

    private static FrameworkElement CreateNoteOverlay(PdfMarkup markup, Color color, Rect rect)
    {
        var size = Math.Min(Math.Max(20, Math.Min(rect.Width, rect.Height)), 38);
        return new Border
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb((byte)(markup.Opacity * 255), color.R, color.G, color.B)),
            BorderBrush = Brushes.DarkGoldenrod,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "i",
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = Math.Max(12, size * 0.6),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private Rect GetImageContentRect()
    {
        if (_currentBitmap is null || OverlayCanvas.ActualWidth <= 0 || OverlayCanvas.ActualHeight <= 0)
        {
            return Rect.Empty;
        }
        var scale = Math.Min(
            OverlayCanvas.ActualWidth / _currentBitmap.PixelWidth,
            OverlayCanvas.ActualHeight / _currentBitmap.PixelHeight);
        var width = _currentBitmap.PixelWidth * scale;
        var height = _currentBitmap.PixelHeight * scale;
        return new Rect(
            (OverlayCanvas.ActualWidth - width) / 2,
            (OverlayCanvas.ActualHeight - height) / 2,
            width,
            height);
    }

    private static Point ClampToRect(Point point, Rect rect) => new(
        Math.Clamp(point.X, rect.Left, rect.Right),
        Math.Clamp(point.Y, rect.Top, rect.Bottom));

    private void DeleteMarkupButton_Click(object sender, RoutedEventArgs e)
    {
        if (MarkupList.SelectedItem is not PdfMarkupViewItem item) return;
        _markups.Remove(item);
        UpdateMarkupCounts();
        RenderMarkupOverlay();
    }

    private void ClearPageButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _markups.Where(item => item.Markup.PageNumber == _currentPageIndex + 1).ToArray())
        {
            _markups.Remove(item);
        }
        UpdateMarkupCounts();
        RenderMarkupOverlay();
    }

    private void ClearAllButton_Click(object sender, RoutedEventArgs e)
    {
        _markups.Clear();
        UpdateMarkupCounts();
        RenderMarkupOverlay();
    }

    private void ChooseAssetButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要嵌入 PDF 的本地图片",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff;*.heic;*.avif|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            AssetPathText.Text = dialog.FileName;
            StatusText.Text = $"已选择插入图片：{IOPath.GetFileName(dialog.FileName)}";
        }
    }

    private void AddTextEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPageIndex < 0 || _pages.Count == 0) return;
        try
        {
            var edit = PdfDocumentToolService.NormalizeTextEdit(
                new PdfTextEdit(
                    _currentPageIndex + 1,
                    SearchTextInput.Text,
                    ReplacementTextInput.Text,
                    ReplaceAllCheck.IsChecked == true),
                _pages.Count);
            _textEdits.Add(new PdfTextEditViewItem(edit));
            SearchTextInput.Clear();
            ReplacementTextInput.Clear();
            UpdateTextEditState();
            StatusText.Text = $"已添加第 {edit.PageNumber} 页文字{(string.IsNullOrEmpty(edit.ReplacementText) ? "删除" : "替换")}任务";
        }
        catch (Exception error)
        {
            ShowError("无法添加文字编辑", error);
        }
    }

    private void DeleteTextEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (TextEditList.SelectedItem is not PdfTextEditViewItem item) return;
        _textEdits.Remove(item);
        UpdateTextEditState();
    }

    private void UpdateTextEditState()
    {
        if (TextEditSummaryText is not null) TextEditSummaryText.Text = $"{_textEdits.Count} 项";
        UpdateState();
    }

    private void UpdateMarkupCounts()
    {
        foreach (var page in _pages)
        {
            page.MarkupCount = _markups.Count(item => item.Markup.PageNumber == page.PageNumber);
        }
        MarkupSummaryText.Text = $"{_markups.Count} 项";
        UpdateState();
    }

    private IReadOnlyList<PdfExistingAnnotationChange> BuildExistingAnnotationChanges()
    {
        var changes = new List<PdfExistingAnnotationChange>();
        foreach (var original in _existingAnnotations.Values)
        {
            var current = _markups.FirstOrDefault(item => item.Matches(original));
            if (current is null)
            {
                changes.Add(new PdfExistingAnnotationChange(
                    original.PageNumber,
                    original.AnnotationIndex,
                    original.Subtype,
                    original.Markup,
                    Delete: true));
            }
            else if (current.Markup != original.Markup)
            {
                changes.Add(new PdfExistingAnnotationChange(
                    original.PageNumber,
                    original.AnnotationIndex,
                    original.Subtype,
                    current.Markup));
            }
        }
        return changes;
    }

    private void CompressionModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DpiText is null) return;
        var mode = GetSelectedCompressionMode();
        var raster = mode != PdfCompressionMode.Lossless;
        DpiText.IsEnabled = raster;
        QualityText.IsEnabled = raster;
        GrayscaleCheck.IsEnabled = raster;
        if (mode == PdfCompressionMode.Balanced)
        {
            DpiText.Text = "150";
            QualityText.Text = "72";
        }
        else if (mode == PdfCompressionMode.SmallSize)
        {
            DpiText.Text = "110";
            QualityText.Text = "52";
        }
        else
        {
            DpiText.Text = "150";
            QualityText.Text = "90";
            GrayscaleCheck.IsChecked = false;
        }
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inputPath is null) return;
        var dialog = new SaveFileDialog
        {
            Title = "导出批注/压缩后的 PDF",
            Filter = "PDF 文件|*.pdf",
            AddExtension = true,
            DefaultExt = ".pdf",
            FileName = IOPath.GetFileNameWithoutExtension(_inputPath) + "_批注压缩.pdf"
        };
        if (dialog.ShowDialog(this) == true)
        {
            await ExportAsync(dialog.FileName);
        }
    }

    private async Task<PdfDocumentToolResult?> ExportAsync(string outputPath, PdfCompressionOptions? qaOptions = null)
    {
        if (_inputPath is null) return null;
        var options = qaOptions ?? new PdfCompressionOptions(
            GetSelectedCompressionMode(),
            ParseInt(DpiText.Text, 150),
            ParseInt(QualityText.Text, 72),
            GrayscaleCheck.IsChecked == true);
        var annotationChanges = BuildExistingAnnotationChanges();
        if (annotationChanges.Count > 0 && options.Mode != PdfCompressionMode.Lossless)
        {
            options = options with { Mode = PdfCompressionMode.Lossless, Dpi = 150, JpegQuality = 90, Grayscale = false };
            if (CompressionModeCombo is not null) CompressionModeCombo.SelectedIndex = 0;
        }
        options = PdfDocumentToolService.NormalizeOptions(options);
        SetBusy(true, options.Mode == PdfCompressionMode.Lossless ? "正在保留矢量并写入批注…" : "正在逐页重压缩并写入批注…");
        try
        {
            var result = await Task.Run(() => _service.Export(
                _inputPath,
                outputPath,
                _markups.Where(item => !item.IsExisting).Select(item => item.Markup).ToArray(),
                options,
                PasswordInput.Password,
                _textEdits.Select(item => item.Edit).ToArray(),
                annotationChanges));
            StatusText.Text = $"已导出 {result.PageCount} 页 · 内容替换 {result.TextReplacementCount} 处 · {FormatBytes(result.SourceBytes)} → {FormatBytes(result.OutputBytes)} · {result.OutputPath}";
            return result;
        }
        catch (Exception error)
        {
            ShowError("PDF 导出失败", error);
            if (_qaMode)
            {
                throw new InvalidOperationException("PDF export failed during QA.", error);
            }
            return null;
        }
        finally
        {
            SetBusy(false);
            UpdateState();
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
            var pdf = FileDropSelection.FirstPdf(files);
            if (pdf is not null)
            {
                await LoadInputAsync(pdf, PasswordInput.Password);
            }
        }
        e.Handled = true;
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.O)
        {
            OpenPdfButton_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            await NavigateAsync(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            await NavigateAsync(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            DeleteMarkupButton_Click(sender, e);
            e.Handled = true;
        }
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
        UpdateState();
    }

    private void UpdateState()
    {
        var hasDocument = _inputPath is not null && _pages.Count > 0 && !_busy;
        if (ExportButton is not null) ExportButton.IsEnabled = hasDocument;
        if (PreviousButton is not null) PreviousButton.IsEnabled = hasDocument && _currentPageIndex > 0;
        if (NextButton is not null) NextButton.IsEnabled = hasDocument && _currentPageIndex >= 0 && _currentPageIndex < _pages.Count - 1;
        if (MarkupSummaryText is not null) MarkupSummaryText.Text = $"{_markups.Count} 项";
        if (TextEditSummaryText is not null) TextEditSummaryText.Text = $"{_textEdits.Count} 项";
    }

    private void ShowError(string title, Exception error)
    {
        StatusText.Text = $"{title}：{error.Message}";
        if (!_qaMode)
        {
            MessageBox.Show(this, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private PdfMarkupKind GetSelectedMarkupKind()
    {
        var value = (MarkupKindCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Highlight";
        return Enum.Parse<PdfMarkupKind>(value, ignoreCase: true);
    }

    private PdfCompressionMode GetSelectedCompressionMode()
    {
        var value = (CompressionModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Lossless";
        return Enum.Parse<PdfCompressionMode>(value, ignoreCase: true);
    }

    private string GetSelectedColorHex() => (ColorCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "#FFD54F";
    private Color GetSelectedColor() => ParseColor(GetSelectedColorHex());

    private static Color ParseColor(string value) =>
        (Color)(ColorConverter.ConvertFromString(value) ?? Colors.Gold);

    private static int ParseInt(string text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static double ParseDouble(string text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static double ParsePercent(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || !double.IsFinite(value))
        {
            throw new FormatException("批注区域百分比必须是有效数字。");
        }
        return value / 100;
    }

    private static void SelectComboByTag(ComboBox comboBox, string value)
    {
        foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), value, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedItem = item;
                return;
            }
        }
    }

    private static string KindLabel(PdfMarkupKind kind) => kind switch
    {
        PdfMarkupKind.Highlight => "高亮",
        PdfMarkupKind.Underline => "下划线",
        PdfMarkupKind.Strikeout => "删除线",
        PdfMarkupKind.Squiggly => "波浪线",
        PdfMarkupKind.Freehand => "自由画笔",
        PdfMarkupKind.Rectangle => "矩形",
        PdfMarkupKind.Text => "文字框",
        PdfMarkupKind.Note => "便签",
        PdfMarkupKind.Stamp => "签章",
        PdfMarkupKind.Whiteout => "内容遮盖",
        PdfMarkupKind.ContentText => "插入正文",
        PdfMarkupKind.Image => "插入图片",
        PdfMarkupKind.Link => "插入链接",
        _ => kind.ToString()
    };

    private static string FormatBytes(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / 1024d / 1024d:F2} MB"
        : $"{bytes / 1024d:F1} KB";

    private static bool IsPdf(string path) => File.Exists(path)
        && string.Equals(IOPath.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    public void EnableQaMode() => _qaMode = true;

    public async Task PrepareQaAsync()
    {
        await _initializationTask;
        await _renderTask;
    }

    public async Task RunQaAsync(string outputDirectory)
    {
        await _initializationTask;
        if (_inputPath is null || _pages.Count < 3)
        {
            throw new InvalidOperationException("PDF 内容编辑 QA 需要至少三页的来源 PDF。");
        }
        var originalInputPath = _inputPath;
        var originalSourceBytes = new FileInfo(_inputPath).Length;
        var sourceHashBefore = Sha256(_inputPath);
        var badgePath = IOPath.Combine(IOPath.GetDirectoryName(_inputPath)!, "insert_badge.png");
        if (!File.Exists(badgePath)) throw new FileNotFoundException("PDF QA 插图素材缺失。", badgePath);
        _markups.Clear();
        _textEdits.Clear();
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(1, PdfMarkupKind.Highlight, 0.12, 0.15, 0.58, 0.075, ColorHex: "#FFD54F", Opacity: 0.48)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(1, PdfMarkupKind.Rectangle, 0.10, 0.31, 0.62, 0.25, ColorHex: "#E5484D", Opacity: 0.95, StrokeWidth: 3)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(1, PdfMarkupKind.Text, 0.16, 0.62, 0.54, 0.13, "本地 PDF 批注 / OFFLINE", "#168CE3", 0.95, 2, 15)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(2, PdfMarkupKind.Note, 0.77, 0.12, 0.07, 0.07, "LGC 本地便签 NOTE-2026", "#FFD54F", 0.95)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(2, PdfMarkupKind.Underline, 0.11, 0.30, 0.50, 0.045, "UNDERLINE-2026", "#168CE3", 0.95, 2.5)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(2, PdfMarkupKind.Strikeout, 0.11, 0.40, 0.50, 0.045, "STRIKE-2026", "#E5484D", 0.95, 2.5)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(2, PdfMarkupKind.Squiggly, 0.11, 0.50, 0.50, 0.05, "SQUIGGLY-2026", "#12A88A", 0.95, 2.5)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(2, PdfMarkupKind.Stamp, 0.63, 0.72, 0.24, 0.085, "APPROVED", "#E5484D", 0.92, 3, 15)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(3, PdfMarkupKind.Freehand, 0.10, 0.17, 0.43, 0.16, "INK-2026", "#168CE3", 0.95, 3, PathData: "0,0.8;0.18,0.12;0.35,0.72;0.58,0.18;0.78,0.68;1,0.25")));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(3, PdfMarkupKind.Whiteout, 0.10, 0.37, 0.44, 0.09)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(3, PdfMarkupKind.ContentText, 0.12, 0.385, 0.40, 0.065, "REPLACED LOCAL CONTENT", "#1C3344", 1, 1, 14)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(3, PdfMarkupKind.Image, 0.62, 0.27, 0.22, 0.16, AssetPath: badgePath)));
        _markups.Add(new PdfMarkupViewItem(new PdfMarkup(3, PdfMarkupKind.Link, 0.12, 0.58, 0.44, 0.075, "LGC LOCAL LINK", "#168CE3", 1, 1.5, 13, LinkTarget: "mailto:offline@example.invalid")));
        _textEdits.Add(new PdfTextEditViewItem(new PdfTextEdit(3, "VECTOR-SOURCE-TOKEN-3", "VECTOR-EDITED-TOKEN-3")));
        var createdTextEditCount = _textEdits.Count;
        var createdMarkupCount = _markups.Count;
        var createdMarkupKinds = _markups.Select(item => item.Markup.Kind.ToString()).Distinct().OrderBy(value => value).ToArray();
        var createdInteractiveNoteCount = _markups.Count(item => item.Markup.Kind == PdfMarkupKind.Note);
        var createdStandardAnnotationCount = _markups.Count(item => item.Markup.Kind is PdfMarkupKind.Highlight or PdfMarkupKind.Note or PdfMarkupKind.Underline or PdfMarkupKind.Strikeout or PdfMarkupKind.Squiggly or PdfMarkupKind.Freehand or PdfMarkupKind.Stamp or PdfMarkupKind.Link);
        var createdImageCount = _markups.Count(item => item.Markup.Kind == PdfMarkupKind.Image);
        var createdLinkCount = _markups.Count(item => item.Markup.Kind == PdfMarkupKind.Link);
        UpdateMarkupCounts();
        UpdateTextEditState();
        PageList.SelectedIndex = 0;
        _currentPageIndex = 0;
        RenderMarkupOverlay();

        var fullDirectory = IOPath.GetFullPath(outputDirectory);
        Directory.CreateDirectory(fullDirectory);
        var losslessPath = IOPath.Combine(fullDirectory, "annotated_lossless.pdf");
        var compressedPath = IOPath.Combine(fullDirectory, "annotated_small_size.pdf");
        var lossless = await ExportAsync(losslessPath, new PdfCompressionOptions(PdfCompressionMode.Lossless, 150, 90));
        var compressed = await ExportAsync(compressedPath, new PdfCompressionOptions(PdfCompressionMode.SmallSize, 110, 52));
        if (lossless is null || compressed is null)
        {
            throw new InvalidOperationException("PDF 内容编辑 QA 导出失败。");
        }
        var sourcePreserved = string.Equals(sourceHashBefore, Sha256(_inputPath), StringComparison.Ordinal);
        var reloadedPath = IOPath.Combine(fullDirectory, "annotated_reloaded_edited.pdf");
        await LoadInputAsync(losslessPath, null);
        var reloadedExistingCount = _markups.Count(item => item.IsExisting);
        var reloadedNote = _markups.FirstOrDefault(item => item.Existing?.Subtype == "/Text")
            ?? throw new InvalidOperationException("PDF 已有批注 QA 未重新载入便签。");
        var reloadedUnderline = _markups.FirstOrDefault(item => item.Existing?.Subtype == "/Underline")
            ?? throw new InvalidOperationException("PDF 已有批注 QA 未重新载入下划线。");
        reloadedNote.Update(reloadedNote.Markup with
        {
            Text = "RELOADED NOTE EDITED",
            ColorHex = "#12A88A",
            XRatio = 0.63,
            YRatio = 0.11,
            WidthRatio = 0.12,
            HeightRatio = 0.10
        });
        _markups.Remove(reloadedUnderline);
        UpdateMarkupCounts();
        MarkupList.SelectedItem = reloadedNote;
        RenderMarkupOverlay();
        var reloadedResult = await ExportAsync(reloadedPath, new PdfCompressionOptions(PdfCompressionMode.Lossless, 150, 90))
            ?? throw new InvalidOperationException("PDF 已有批注重新编辑导出失败。");
        var reopenedAnnotations = _service.ReadEditableAnnotations(reloadedPath);
        var reopenedNote = reopenedAnnotations.FirstOrDefault(item => item.Subtype == "/Text" && item.Markup.Text == "RELOADED NOTE EDITED")
            ?? throw new InvalidOperationException("PDF 已有便签内容修改未写回。");
        var existingAnnotationEditVerified = reopenedNote.Markup.ColorHex == "#12A88A"
            && Math.Abs(reopenedNote.Markup.XRatio - 0.63) < 0.01;
        var existingAnnotationDeleteVerified = reopenedAnnotations.All(item => item.Subtype != "/Underline");
        if (!existingAnnotationEditVerified || !existingAnnotationDeleteVerified)
        {
            throw new InvalidOperationException("PDF 已有批注修改或删除重新打开验证失败。");
        }
        _qaReport = new
        {
            status = "passed",
            sourcePath = originalInputPath,
            sourceBytes = originalSourceBytes,
            sourcePreserved,
            pageCount = _pages.Count,
            markupCount = createdMarkupCount,
            markupKinds = createdMarkupKinds,
            interactiveNoteCount = createdInteractiveNoteCount,
            standardAnnotationMarkupCount = createdStandardAnnotationCount,
            textEditCount = createdTextEditCount,
            textReplacementCount = lossless.TextReplacementCount,
            insertedImageCount = createdImageCount,
            insertedLinkCount = createdLinkCount,
            reloadedExistingAnnotationCount = reloadedExistingCount,
            reopenedEditableAnnotationCount = reopenedAnnotations.Count,
            existingAnnotationEditVerified,
            existingAnnotationDeleteVerified,
            lossless = ResultReport(lossless),
            compressed = ResultReport(compressed),
            reloadedEdited = ResultReport(reloadedResult),
            compressionRatio = compressed.OutputBytes / (double)compressed.SourceBytes,
            offline = true
        };
        StatusText.Text = "PDF 工具 QA 已通过：已有批注重新载入、修改、删除与非覆盖导出均通过";
    }

    public void WriteQaReport(string path)
    {
        if (_qaReport is null) throw new InvalidOperationException("PDF 内容编辑 QA 尚未运行。");
        Directory.CreateDirectory(IOPath.GetDirectoryName(path)!);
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
        Directory.CreateDirectory(IOPath.GetDirectoryName(outputPath)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(renderTarget));
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    private static object ResultReport(PdfDocumentToolResult result) => new
    {
        path = result.OutputPath,
        result.PageCount,
        result.MarkupCount,
        compressionMode = result.CompressionMode.ToString(),
        result.SourceBytes,
        result.OutputBytes,
        result.PreservedVectorContent,
        result.SourcePreserved,
        result.TextEditCount,
        result.TextReplacementCount,
        sha256 = Sha256(result.OutputPath)
    };

    private static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    public sealed class PdfToolPageItem(int pageNumber) : INotifyPropertyChanged
    {
        private int _markupCount;
        public int PageNumber { get; } = pageNumber;
        public string Label => $"第 {PageNumber} 页";
        public int MarkupCount
        {
            get => _markupCount;
            set
            {
                if (_markupCount == value) return;
                _markupCount = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarkupCount)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountVisibility)));
            }
        }
        public Visibility CountVisibility => MarkupCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class PdfMarkupViewItem : INotifyPropertyChanged
    {
        private PdfMarkup _markup;

        public PdfMarkupViewItem(PdfMarkup markup, PdfExistingAnnotation? existing = null)
        {
            _markup = markup;
            Existing = existing;
        }

        public PdfMarkup Markup => _markup;
        public PdfExistingAnnotation? Existing { get; }
        public bool IsExisting => Existing is not null;
        public string DisplayText => $"{(IsExisting ? "↻ " : string.Empty)}第 {Markup.PageNumber} 页 · {KindLabel(Markup.Kind)} · {(string.IsNullOrWhiteSpace(Markup.Text) ? "无文字" : Markup.Text)}";
        public string Tooltip => $"{DisplayText}\n区域：{Markup.XRatio:P0}, {Markup.YRatio:P0}, {Markup.WidthRatio:P0} × {Markup.HeightRatio:P0}";

        public bool Matches(PdfExistingAnnotation annotation) => Existing is not null
            && Existing.PageNumber == annotation.PageNumber
            && Existing.AnnotationIndex == annotation.AnnotationIndex
            && string.Equals(Existing.Subtype, annotation.Subtype, StringComparison.Ordinal);

        public void Update(PdfMarkup markup)
        {
            _markup = markup;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Markup)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Tooltip)));
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class PdfTextEditViewItem(PdfTextEdit edit)
    {
        public PdfTextEdit Edit { get; } = edit;
        public string DisplayText => $"第 {Edit.PageNumber} 页 · {Edit.SearchText} → {(string.IsNullOrEmpty(Edit.ReplacementText) ? "[删除]" : Edit.ReplacementText)}";
        public string Tooltip => $"{DisplayText}\n{(Edit.ReplaceAll ? "替换全部匹配" : "只替换第一个匹配")}";
    }
}
