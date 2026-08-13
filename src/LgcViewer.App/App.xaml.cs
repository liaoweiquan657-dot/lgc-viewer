using System.IO;
using System.Windows;
using LgcViewer.Core;

namespace LgcViewer.App;

public partial class App : Application
{
    internal ScreenshotHotkeyService ScreenshotHotkeyService { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var startupPath = e.Args.FirstOrDefault(File.Exists);
        var captureIndex = Array.IndexOf(e.Args, "--qa-capture");
        var capturePath = captureIndex >= 0 && captureIndex + 1 < e.Args.Length
            ? Path.GetFullPath(e.Args[captureIndex + 1])
            : null;
        var qaExportIndex = Array.IndexOf(e.Args, "--qa-export");
        var qaExportPath = qaExportIndex >= 0 && qaExportIndex + 1 < e.Args.Length
            ? Path.GetFullPath(e.Args[qaExportIndex + 1])
            : null;
        var stateIndex = Array.IndexOf(e.Args, "--qa-state");
        var qaState = stateIndex >= 0 && stateIndex + 1 < e.Args.Length
            ? e.Args[stateIndex + 1]
            : "fit";
        var fileActionsIndex = Array.IndexOf(e.Args, "--qa-file-actions");
        var fileActionsDirectory = fileActionsIndex >= 0 && fileActionsIndex + 1 < e.Args.Length
            ? Path.GetFullPath(e.Args[fileActionsIndex + 1])
            : null;
        var recycleReportIndex = Array.IndexOf(e.Args, "--qa-recycle-report");
        var recycleReportPath = recycleReportIndex >= 0 && recycleReportIndex + 1 < e.Args.Length
            ? Path.GetFullPath(e.Args[recycleReportIndex + 1])
            : null;
        var largeMultiframeReportIndex = Array.IndexOf(e.Args, "--qa-large-multiframe-report");
        var largeMultiframeReportPath = largeMultiframeReportIndex >= 0 && largeMultiframeReportIndex + 1 < e.Args.Length
            ? Path.GetFullPath(e.Args[largeMultiframeReportIndex + 1])
            : null;
        var dropContractIndex = Array.IndexOf(e.Args, "--qa-drop-contract");
        var dropContractReportPath = dropContractIndex >= 0 && dropContractIndex + 1 < e.Args.Length
            ? Path.GetFullPath(e.Args[dropContractIndex + 1])
            : null;
        var stabilitySecondsIndex = Array.IndexOf(e.Args, "--qa-stability-seconds");
        var stabilitySeconds = stabilitySecondsIndex >= 0 && stabilitySecondsIndex + 1 < e.Args.Length
            && int.TryParse(e.Args[stabilitySecondsIndex + 1], out var parsedStabilitySeconds)
                ? parsedStabilitySeconds
                : 0;
        var stabilityReportIndex = Array.IndexOf(e.Args, "--qa-stability-report");
        var stabilityReportPath = stabilityReportIndex >= 0 && stabilityReportIndex + 1 < e.Args.Length
            ? Path.GetFullPath(e.Args[stabilityReportIndex + 1])
            : null;
        var passwordIndex = Array.IndexOf(e.Args, "--pdf-password");
        var pdfPassword = passwordIndex >= 0 && passwordIndex + 1 < e.Args.Length
            ? e.Args[passwordIndex + 1]
            : null;
        var openPdfImposition = e.Args.Any(argument =>
            string.Equals(argument, "--pdf-imposition", StringComparison.OrdinalIgnoreCase));
        var openPdfPageManager = e.Args.Any(argument =>
            string.Equals(argument, "--pdf-page-manager", StringComparison.OrdinalIgnoreCase));
        var openPdfDocumentTools = e.Args.Any(argument =>
            string.Equals(argument, "--pdf-tools", StringComparison.OrdinalIgnoreCase));
        var openImagePdf = e.Args.Any(argument =>
            string.Equals(argument, "--image-pdf", StringComparison.OrdinalIgnoreCase));
        var openImageEditor = e.Args.Any(argument =>
            string.Equals(argument, "--image-editor", StringComparison.OrdinalIgnoreCase));
        var openImageInfo = e.Args.Any(argument =>
            string.Equals(argument, "--image-info", StringComparison.OrdinalIgnoreCase));
        var openImageBatch = e.Args.Any(argument =>
            string.Equals(argument, "--image-batch", StringComparison.OrdinalIgnoreCase));
        var openImageCollage = e.Args.Any(argument =>
            string.Equals(argument, "--image-collage", StringComparison.OrdinalIgnoreCase));
        var openImagePrint = e.Args.Any(argument =>
            string.Equals(argument, "--image-print", StringComparison.OrdinalIgnoreCase));
        var openLocalOcr = e.Args.Any(argument =>
            string.Equals(argument, "--local-ocr", StringComparison.OrdinalIgnoreCase));
        var useQaHotkeyDefaults = capturePath is not null && openLocalOcr;
        ScreenshotHotkeyService = new ScreenshotHotkeyService(
            useQaHotkeyDefaults ? ScreenshotHotkeyPreferences.Default : null,
            persistChanges: !useQaHotkeyDefaults);
        ScreenshotHotkeyService.Pressed += ScreenshotHotkeyService_Pressed;
        var optionValueIndexes = new HashSet<int>();
        foreach (var optionIndex in new[] { captureIndex, qaExportIndex, stateIndex, fileActionsIndex, recycleReportIndex, largeMultiframeReportIndex, passwordIndex, dropContractIndex, stabilitySecondsIndex, stabilityReportIndex })
        {
            if (optionIndex >= 0 && optionIndex + 1 < e.Args.Length)
            {
                optionValueIndexes.Add(optionIndex + 1);
            }
        }
        var startupImages = e.Args
            .Select((argument, index) => (argument, index))
            .Where(item => !optionValueIndexes.Contains(item.index))
            .Select(item => item.argument)
            .Where(File.Exists)
            .Where(ImageFileCatalog.IsSupported)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var startupOcrSources = e.Args
            .Select((argument, index) => (argument, index))
            .Where(item => !optionValueIndexes.Contains(item.index))
            .Select(item => item.argument)
            .Where(File.Exists)
            .Where(path => ImageFileCatalog.IsSupported(path)
                || string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var startupPdfs = e.Args
            .Select((argument, index) => (argument, index))
            .Where(item => !optionValueIndexes.Contains(item.index))
            .Select(item => item.argument)
            .Where(File.Exists)
            .Where(path => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var isPdf = startupPath is not null && string.Equals(Path.GetExtension(startupPath), ".pdf", StringComparison.OrdinalIgnoreCase);
        Window window = openPdfDocumentTools
            ? new PdfDocumentToolsWindow(startupPdfs.FirstOrDefault(), pdfPassword)
            : openPdfPageManager
            ? new PdfPageManagerWindow(startupPdfs, pdfPassword)
            : openLocalOcr
            ? new LocalOcrWindow(startupOcrSources)
            : openImageInfo && startupPath is not null && !isPdf
            ? new ImageInfoWindow(startupPath)
            : openImageEditor && startupPath is not null && !isPdf
            ? new ImageEditorWindow(startupPath)
            : openImageBatch
            ? new BatchImageWindow(startupImages)
            : openImageCollage
            ? new ImageCollageWindow(startupImages)
            : openImagePrint
            ? new ImagePrintWindow(startupImages)
            : openImagePdf
            ? new ImageToPdfWindow(startupImages)
            : isPdf
            ? openPdfImposition
                ? new PdfImpositionWindow(startupPath, pdfPassword)
                : new PdfReaderWindow(startupPath, pdfPassword)
            : new MainWindow(startupPath);
        MainWindow = window;
        if (capturePath is not null && window is ImageToPdfWindow imagePdfQaWindow)
        {
            imagePdfQaWindow.EnableQaMode();
            if (string.Equals(qaState, "image-pdf-1x1", StringComparison.OrdinalIgnoreCase))
            {
                imagePdfQaWindow.ConfigureQaGrid(1, 1);
            }
        }
        if (capturePath is not null && window is BatchImageWindow batchQaWindow)
        {
            batchQaWindow.EnableQaMode();
        }
        if (capturePath is not null && window is ImageCollageWindow collageQaWindow)
        {
            collageQaWindow.EnableQaMode();
        }
        if (capturePath is not null && window is ImagePrintWindow printQaWindow)
        {
            printQaWindow.EnableQaMode();
        }
        if (capturePath is not null && window is LocalOcrWindow ocrQaWindow)
        {
            ocrQaWindow.EnableQaMode();
        }
        if (capturePath is not null && window is PdfPageManagerWindow managerQaWindow)
        {
            managerQaWindow.EnableQaMode();
        }
        if (capturePath is not null && window is PdfDocumentToolsWindow documentToolsQaWindow)
        {
            documentToolsQaWindow.EnableQaMode();
        }
        if (capturePath is not null || fileActionsDirectory is not null || recycleReportPath is not null || largeMultiframeReportPath is not null || dropContractReportPath is not null || stabilityReportPath is not null)
        {
            var captured = false;
            window.ContentRendered += async (_, _) =>
            {
                if (captured)
                {
                    return;
                }

                captured = true;
                try
                {
                    await Task.Delay(300);
                    if (dropContractReportPath is not null)
                    {
                        await FileDropContractVerifier.VerifyAndWriteAsync(
                            window,
                            startupPath ?? throw new InvalidOperationException("拖放契约 QA 需要一个本地来源文件。"),
                            dropContractReportPath);
                        Shutdown(0);
                        return;
                    }
                    if (stabilityReportPath is not null)
                    {
                        if (window is not MainWindow stabilityWindow || stabilitySeconds < 30)
                        {
                            throw new InvalidOperationException("长稳 QA 需要主查看器、至少 30 秒和报告路径。");
                        }
                        await stabilityWindow.PrepareQaAsync();
                        await stabilityWindow.RunQaStabilityAsync(TimeSpan.FromSeconds(stabilitySeconds), stabilityReportPath);
                        Shutdown(0);
                        return;
                    }
                    if (window is ImageToPdfWindow imagePdfWindow)
                    {
                        await imagePdfWindow.PrepareQaAsync();
                        if (qaExportPath is not null)
                        {
                            await imagePdfWindow.ExportQaAsync(qaExportPath);
                        }
                    }
                    else if (window is ImageEditorWindow imageEditorWindow)
                    {
                        await imageEditorWindow.PrepareQaAsync();
                        if (qaExportPath is null)
                        {
                            throw new InvalidOperationException("图片编辑器 QA 需要 --qa-export 输出路径。");
                        }

                        await imageEditorWindow.RunQaScenarioAsync(qaExportPath);
                    }
                    else if (window is BatchImageWindow batchImageWindow)
                    {
                        await batchImageWindow.PrepareQaAsync();
                        if (qaExportPath is null)
                        {
                            throw new InvalidOperationException("图片批处理 QA 需要 --qa-export 输出文件夹。");
                        }

                        await batchImageWindow.RunQaAsync(qaExportPath);
                    }
                    else if (window is ImageCollageWindow collageWindow)
                    {
                        await collageWindow.PrepareQaAsync();
                        if (qaExportPath is null)
                        {
                            throw new InvalidOperationException("图片拼接 QA 需要 --qa-export 输出文件夹。");
                        }

                        await collageWindow.RunQaAsync(qaExportPath);
                    }
                    else if (window is ImagePrintWindow printWindow)
                    {
                        await printWindow.PrepareQaAsync();
                        if (qaExportPath is null)
                        {
                            throw new InvalidOperationException("高级图片打印 QA 需要 --qa-export 输出文件夹。");
                        }

                        await printWindow.RunQaAsync(qaExportPath);
                    }
                    else if (window is LocalOcrWindow ocrWindow)
                    {
                        await ocrWindow.PrepareQaAsync();
                        if (qaExportPath is null)
                        {
                            throw new InvalidOperationException("纯本地 OCR QA 需要 --qa-export 输出文件夹。");
                        }

                        await ocrWindow.RunQaAsync(qaExportPath);
                    }
                    else if (window is PdfPageManagerWindow managerWindow)
                    {
                        await managerWindow.PrepareQaAsync();
                        if (qaExportPath is null)
                        {
                            throw new InvalidOperationException("PDF 页面管理 QA 需要 --qa-export 输出文件夹。");
                        }

                        await managerWindow.RunQaAsync(qaExportPath);
                    }
                    else if (window is PdfDocumentToolsWindow documentToolsWindow)
                    {
                        await documentToolsWindow.PrepareQaAsync();
                        if (qaExportPath is null)
                        {
                            throw new InvalidOperationException("PDF 内容编辑 QA 需要 --qa-export 输出文件夹。");
                        }

                        await documentToolsWindow.RunQaAsync(qaExportPath);
                    }
                    else if (window is PdfImpositionWindow pdfWindow)
                    {
                        await pdfWindow.PrepareQaAsync();
                    }
                    else if (window is PdfReaderWindow pdfReaderWindow)
                    {
                        await pdfReaderWindow.PrepareQaAsync();
                        await pdfReaderWindow.ApplyQaStateAsync(qaState);
                    }
                    else if (window is MainWindow imageWindow)
                    {
                        await imageWindow.PrepareQaAsync();
                        if (largeMultiframeReportPath is not null)
                        {
                            await imageWindow.RunQaLargeMultiframeAsync(largeMultiframeReportPath);
                        }
                        else if (string.Equals(qaState, "rapid-navigation", StringComparison.OrdinalIgnoreCase))
                        {
                            await imageWindow.RunQaNavigationSweepAsync();
                        }
                        else if (string.Equals(qaState, "wrap-next", StringComparison.OrdinalIgnoreCase))
                        {
                            await imageWindow.RunQaWrapNavigationAsync();
                        }
                        else if (string.Equals(qaState, "slideshow", StringComparison.OrdinalIgnoreCase))
                        {
                            await imageWindow.RunQaSlideshowCycleAsync();
                        }
                        else if (string.Equals(qaState, "shortcut-compat", StringComparison.OrdinalIgnoreCase))
                        {
                            await imageWindow.RunQaShortcutCompatibilityAsync();
                        }
                        else if (string.Equals(qaState, "chrome-animation", StringComparison.OrdinalIgnoreCase))
                        {
                            await imageWindow.RunQaChromeAnimationAsync();
                        }
                        else
                        {
                            imageWindow.ApplyQaState(qaState);
                            if (string.Equals(qaState, "filmstrip", StringComparison.OrdinalIgnoreCase))
                            {
                                await imageWindow.PrepareFilmstripQaAsync();
                            }
                        }

                        if (capturePath is not null
                            && string.Equals(qaState, "lock-mode", StringComparison.OrdinalIgnoreCase))
                        {
                            imageWindow.WritePinnedModeQaReport(capturePath + ".json");
                        }

                        if (capturePath is not null
                            && string.Equals(qaState, "overview", StringComparison.OrdinalIgnoreCase))
                        {
                            imageWindow.WriteOverviewQaReport(capturePath + ".json");
                        }

                        if (capturePath is not null
                            && string.Equals(qaState, "idle-chrome", StringComparison.OrdinalIgnoreCase))
                        {
                            imageWindow.WriteInteractionChromeQaReport(capturePath + ".json");
                        }

                        if (capturePath is not null
                            && string.Equals(qaState, "ui-fidelity", StringComparison.OrdinalIgnoreCase))
                        {
                            imageWindow.WriteUiFidelityQaReport(capturePath + ".json");
                        }

                        if (capturePath is not null
                            && string.Equals(qaState, "chrome-animation", StringComparison.OrdinalIgnoreCase))
                        {
                            imageWindow.WriteChromeAnimationQaReport(capturePath + ".json");
                        }

                        if (fileActionsDirectory is not null)
                        {
                            imageWindow.RunFileActionsQa(fileActionsDirectory);
                        }

                        if (recycleReportPath is not null)
                        {
                            imageWindow.RunRecycleBinQa(recycleReportPath);
                        }
                    }

                    await Task.Delay(100);
                    if (capturePath is not null)
                    {
                        if (window is ImageToPdfWindow imagePdfReportWindow)
                        {
                            imagePdfReportWindow.WriteQaReport(capturePath + ".json");
                        }

                        if (window is ImageInfoWindow imageInfoReportWindow)
                        {
                            imageInfoReportWindow.WriteQaReport(capturePath + ".json");
                        }

                        if (window is ImageEditorWindow imageEditorReportWindow)
                        {
                            imageEditorReportWindow.WriteQaReport(capturePath + ".json");
                        }

                        if (window is BatchImageWindow batchReportWindow)
                        {
                            batchReportWindow.WriteQaReport(capturePath + ".json");
                        }

                        if (window is ImageCollageWindow collageReportWindow)
                        {
                            collageReportWindow.WriteQaReport(capturePath + ".json");
                        }

                        if (window is ImagePrintWindow printReportWindow)
                        {
                            printReportWindow.WriteQaReport(capturePath + ".json");
                        }

                        if (window is LocalOcrWindow ocrReportWindow)
                        {
                            ocrReportWindow.WriteQaReport(capturePath + ".json");
                        }

                        if (window is PdfPageManagerWindow managerReportWindow)
                        {
                            managerReportWindow.WriteQaReport(capturePath + ".json");
                        }

                        if (window is PdfDocumentToolsWindow documentToolsReportWindow)
                        {
                            documentToolsReportWindow.WriteQaReport(capturePath + ".json");
                        }

                        if (window is PdfImpositionWindow impositionReportWindow)
                        {
                            impositionReportWindow.WriteQaReport(capturePath + ".json");
                        }

                        if (window is MainWindow fullscreenImageWindow
                            && string.Equals(qaState, "fullscreen", StringComparison.OrdinalIgnoreCase))
                        {
                            fullscreenImageWindow.WriteFullscreenQaReport(capturePath + ".json");
                        }

                        if (window is MainWindow menuImageWindow
                            && string.Equals(qaState, "menu", StringComparison.OrdinalIgnoreCase))
                        {
                            menuImageWindow.WriteMenuQaReport(capturePath + ".json");
                        }

                        if (window is MainWindow slideshowImageWindow
                            && string.Equals(qaState, "slideshow", StringComparison.OrdinalIgnoreCase))
                        {
                            slideshowImageWindow.WriteSlideshowQaReport(capturePath + ".json");
                        }

                        if (window is MainWindow shortcutImageWindow
                            && string.Equals(qaState, "shortcut-compat", StringComparison.OrdinalIgnoreCase))
                        {
                            shortcutImageWindow.WriteShortcutQaReport(capturePath + ".json");
                        }

                        if (window is MainWindow formatImageWindow
                            && string.Equals(qaState, "format", StringComparison.OrdinalIgnoreCase))
                        {
                            formatImageWindow.WriteFormatQaReport(capturePath + ".json");
                        }

                        if (window is MainWindow filmstripImageWindow
                            && string.Equals(qaState, "filmstrip", StringComparison.OrdinalIgnoreCase))
                        {
                            filmstripImageWindow.WriteFilmstripQaReport(capturePath + ".json");
                        }

                        switch (window)
                        {
                            case ImageInfoWindow imageInfoCaptureWindow:
                                imageInfoCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case ImageToPdfWindow imagePdfCaptureWindow:
                                imagePdfCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case ImageEditorWindow imageEditorCaptureWindow:
                                imageEditorCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case BatchImageWindow batchCaptureWindow:
                                batchCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case ImageCollageWindow collageCaptureWindow:
                                collageCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case ImagePrintWindow printCaptureWindow:
                                printCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case LocalOcrWindow ocrCaptureWindow:
                                ocrCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case PdfPageManagerWindow managerCaptureWindow:
                                managerCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case PdfDocumentToolsWindow documentToolsCaptureWindow:
                                documentToolsCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case PdfImpositionWindow pdfCaptureWindow:
                                pdfCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case PdfReaderWindow pdfReaderCaptureWindow:
                                pdfReaderCaptureWindow.CaptureClientToPng(capturePath);
                                break;
                            case MainWindow imageCaptureWindow:
                                imageCaptureWindow.CaptureActiveViewToPng(capturePath);
                                break;
                        }
                    }
                    Shutdown(0);
                }
                catch (Exception error)
                {
                    var errorPath = capturePath is not null
                        ? capturePath + ".error.txt"
                        : dropContractReportPath is not null
                            ? dropContractReportPath + ".error.txt"
                            : stabilityReportPath is not null
                                ? stabilityReportPath + ".error.txt"
                                : recycleReportPath is not null
                                    ? recycleReportPath + ".error.txt"
                                    : largeMultiframeReportPath is not null
                                        ? largeMultiframeReportPath + ".error.txt"
                                        : Path.Combine(fileActionsDirectory!, "qa.error.txt");
                    Directory.CreateDirectory(Path.GetDirectoryName(errorPath)!);
                    File.WriteAllText(errorPath, error.ToString());
                    Shutdown(1);
                }
            };
        }

        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ScreenshotHotkeyService is not null)
        {
            ScreenshotHotkeyService.Pressed -= ScreenshotHotkeyService_Pressed;
            ScreenshotHotkeyService.Dispose();
        }

        base.OnExit(e);
    }

    private async void ScreenshotHotkeyService_Pressed()
    {
        try
        {
            var ocrWindow = Windows.OfType<LocalOcrWindow>().FirstOrDefault();
            if (ocrWindow is null)
            {
                ocrWindow = new LocalOcrWindow();
                if (MainWindow is { IsVisible: true } owner)
                {
                    ocrWindow.Owner = owner;
                }

                ocrWindow.Show();
            }
            else if (!ocrWindow.IsVisible)
            {
                ocrWindow.Show();
            }

            if (ocrWindow.WindowState == WindowState.Minimized)
            {
                ocrWindow.WindowState = WindowState.Normal;
            }

            await ocrWindow.StartScreenshotRecognitionFromHotkeyAsync();
        }
        catch (Exception error)
        {
            System.Windows.MessageBox.Show(
                error.Message,
                "截图识字失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
