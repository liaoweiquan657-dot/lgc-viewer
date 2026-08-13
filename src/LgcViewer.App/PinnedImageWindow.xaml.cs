using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LgcViewer.App;

public partial class PinnedImageWindow : Window
{
    private readonly double _lockedLeft;
    private readonly double _lockedTop;
    private readonly double _lockedWidth;
    private readonly double _lockedHeight;
    private bool _enforcingBounds;

    public PinnedImageWindow(BitmapSource source, double width, double height, double left, double top)
    {
        InitializeComponent();
        _lockedWidth = Math.Max(80, width);
        _lockedHeight = Math.Max(80, height);
        _lockedLeft = left;
        _lockedTop = top;
        Width = _lockedWidth;
        Height = _lockedHeight;
        Left = _lockedLeft;
        Top = _lockedTop;
        UpdateImage(source);
        LocationChanged += (_, _) => EnforceLockedBounds();
        SizeChanged += (_, _) => EnforceLockedBounds();
    }

    public event EventHandler? UnlockRequested;

    public bool PinnedImageAcceptsInput => PinnedImage.IsHitTestVisible;

    public bool UnlockButtonAcceptsInput => UnlockButton.IsHitTestVisible;

    public bool FixedPositionEnforced => true;

    public void UpdateImage(BitmapSource source) => PinnedImage.Source = source;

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

    private void UnlockButton_Click(object sender, RoutedEventArgs e) => UnlockRequested?.Invoke(this, EventArgs.Empty);

    private void EnforceLockedBounds()
    {
        if (_enforcingBounds)
        {
            return;
        }

        _enforcingBounds = true;
        try
        {
            Left = _lockedLeft;
            Top = _lockedTop;
            Width = _lockedWidth;
            Height = _lockedHeight;
        }
        finally
        {
            _enforcingBounds = false;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            UnlockRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }
}
