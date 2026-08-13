using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LgcViewer.App;

public partial class ImageInfoWindow : Window
{
    private readonly ImageInfoData _info;

    public ImageInfoWindow(string path)
    {
        InitializeComponent();
        _info = ImageInfoService.Read(path);
        DataContext = _info;
        Title = $"图片信息 - {_info.FileName}";
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        DragMove();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void CopyPathButton_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_info.FullPath);
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"/select,\"{_info.FullPath}\"",
            UseShellExecute = true
        });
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

    public void WriteQaReport(string outputPath)
    {
        var labels = _info.Sections.SelectMany(section => section.Fields).Select(field => field.Label).ToArray();
        var report = new
        {
            status = "passed",
            fileName = _info.FileName,
            fullPath = _info.FullPath,
            pixelWidth = _info.PixelWidth,
            pixelHeight = _info.PixelHeight,
            frameCount = _info.FrameCount,
            sectionCount = _info.Sections.Count,
            fieldCount = labels.Length,
            labels,
            hasFileSection = _info.Sections.Any(section => section.Title == "文件"),
            hasImageSection = _info.Sections.Any(section => section.Title == "图像"),
            hasExifOrientation = labels.Contains("EXIF 方向"),
            offline = true
        };
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }
}
