using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace LgcViewer.App;

public partial class ScreenshotSelectionWindow : Window
{
    private readonly DesktopCapture _capture;
    private bool _selecting;
    private Point _start;
    private Point _end;

    public ScreenshotSelectionWindow(DesktopCapture capture)
    {
        _capture = capture;
        InitializeComponent();
        DesktopImage.Source = capture.Image;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
        };
    }

    public BitmapSource? SelectedBitmap { get; private set; }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _selecting = true;
        _start = Clamp(e.GetPosition(CaptureRoot));
        _end = _start;
        CaptureMouse();
        UpdateSelection();
        e.Handled = true;
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_selecting)
        {
            return;
        }

        _end = Clamp(e.GetPosition(CaptureRoot));
        UpdateSelection();
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_selecting)
        {
            return;
        }

        _end = Clamp(e.GetPosition(CaptureRoot));
        _selecting = false;
        ReleaseMouseCapture();
        var selection = GetSelection();
        if (selection.Width < 8 || selection.Height < 8 || ActualWidth <= 0 || ActualHeight <= 0)
        {
            SelectionRectangle.Visibility = Visibility.Collapsed;
            return;
        }

        var x = Math.Clamp((int)Math.Floor(selection.Left / ActualWidth * _capture.Image.PixelWidth), 0, _capture.Image.PixelWidth - 1);
        var y = Math.Clamp((int)Math.Floor(selection.Top / ActualHeight * _capture.Image.PixelHeight), 0, _capture.Image.PixelHeight - 1);
        var right = Math.Clamp((int)Math.Ceiling(selection.Right / ActualWidth * _capture.Image.PixelWidth), x + 1, _capture.Image.PixelWidth);
        var bottom = Math.Clamp((int)Math.Ceiling(selection.Bottom / ActualHeight * _capture.Image.PixelHeight), y + 1, _capture.Image.PixelHeight);
        SelectedBitmap = ImageEditEngine.Crop(_capture.Image, new Int32Rect(x, y, right - x, bottom - y));
        DialogResult = true;
        Close();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private Point Clamp(Point point) => new(
        Math.Clamp(point.X, 0, Math.Max(0, CaptureRoot.ActualWidth)),
        Math.Clamp(point.Y, 0, Math.Max(0, CaptureRoot.ActualHeight)));

    private Rect GetSelection() => new(
        new Point(Math.Min(_start.X, _end.X), Math.Min(_start.Y, _end.Y)),
        new Point(Math.Max(_start.X, _end.X), Math.Max(_start.Y, _end.Y)));

    private void UpdateSelection()
    {
        var rect = GetSelection();
        Canvas.SetLeft(SelectionRectangle, rect.Left);
        Canvas.SetTop(SelectionRectangle, rect.Top);
        SelectionRectangle.Width = rect.Width;
        SelectionRectangle.Height = rect.Height;
        SelectionRectangle.Visibility = rect.Width >= 2 && rect.Height >= 2 ? Visibility.Visible : Visibility.Collapsed;
    }
}

internal static class DesktopCaptureService
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const int SrcCopy = 0x00CC0020;
    private const int CaptureBlt = 0x40000000;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint windowHandle);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint windowHandle, nint deviceContext);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint deviceContext);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleBitmap(nint deviceContext, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint deviceContext, nint graphicsObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        nint destination,
        int destinationX,
        int destinationY,
        int width,
        int height,
        nint source,
        int sourceX,
        int sourceY,
        int rasterOperation);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint graphicsObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint deviceContext);

    public static DesktopCapture CaptureVirtualDesktop()
    {
        var left = GetSystemMetrics(SmXVirtualScreen);
        var top = GetSystemMetrics(SmYVirtualScreen);
        var width = GetSystemMetrics(SmCxVirtualScreen);
        var height = GetSystemMetrics(SmCyVirtualScreen);
        if (width < 1 || height < 1)
        {
            throw new InvalidOperationException("无法读取当前屏幕尺寸。");
        }

        var screenDc = GetDC(0);
        var memoryDc = CreateCompatibleDC(screenDc);
        var bitmapHandle = CreateCompatibleBitmap(screenDc, width, height);
        var previousObject = SelectObject(memoryDc, bitmapHandle);
        try
        {
            if (screenDc == 0 || memoryDc == 0 || bitmapHandle == 0
                || !BitBlt(memoryDc, 0, 0, width, height, screenDc, left, top, SrcCopy | CaptureBlt))
            {
                throw new InvalidOperationException("Windows 未能读取屏幕画面。");
            }

            var image = Imaging.CreateBitmapSourceFromHBitmap(
                bitmapHandle,
                0,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return new DesktopCapture(image, left, top, width, height);
        }
        finally
        {
            if (previousObject != 0 && memoryDc != 0)
            {
                SelectObject(memoryDc, previousObject);
            }
            if (bitmapHandle != 0)
            {
                DeleteObject(bitmapHandle);
            }
            if (memoryDc != 0)
            {
                DeleteDC(memoryDc);
            }
            if (screenDc != 0)
            {
                ReleaseDC(0, screenDc);
            }
        }
    }
}

public sealed record DesktopCapture(BitmapSource Image, int Left, int Top, int Width, int Height);
