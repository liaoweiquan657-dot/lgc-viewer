using LgcViewer.Core;
using LgcViewer.Pdf;

var tests = new (string Name, Action Run)[]
{
    ("rotation normalizes negative", () => Equal(270, ViewportMath.NormalizeRotation(-90))),
    ("rotation normalizes overflow", () => Equal(90, ViewportMath.NormalizeRotation(450))),
    ("rotated extent swaps dimensions", () => Equal((600d, 800d), ViewportMath.RotatedExtent(800, 600, 90))),
    ("fit landscape", () => Close(1.15, ViewportMath.CalculateFitZoom(800, 600, 1000, 800, 0, 40))),
    ("fit rotated landscape", () => Close(0.9, ViewportMath.CalculateFitZoom(800, 600, 1000, 800, 90, 40))),
    ("zoom clamps minimum", () => Close(ViewportMath.MinimumZoom, ViewportMath.ClampZoom(0.001))),
    ("zoom clamps maximum", () => Close(ViewportMath.MaximumZoom, ViewportMath.ClampZoom(100))),
    ("zoom anchor remains stable", VerifyZoomAnchor),
    ("small image pan is preserved and bounded to viewport edge", VerifySmallImagePanPreserved),
    ("pan clamps oversized image to visible edges", VerifyPanClamp),
    ("pan clamp honors rotated image extent", VerifyRotatedPanClamp),
    ("overview geometry tracks visible viewport", VerifyOverviewGeometry),
    ("overview center maps to centered pan", VerifyOverviewCenterPan),
    ("overview edge navigation clamps pan", VerifyOverviewEdgePan),
    ("100 percent zoom is pixel accurate at 100 DPI scale", () =>
    {
        Close(1.0, DpiZoomMath.RenderScaleForDisplayPercent(100, 1.0));
        Close(100, DpiZoomMath.DisplayPercentForRenderScale(1.0, 1.0));
    }),
    ("100 percent zoom is pixel accurate at 125 DPI scale", () =>
    {
        var renderScale = DpiZoomMath.RenderScaleForDisplayPercent(100, 1.25);
        Close(0.8, renderScale);
        Close(100, DpiZoomMath.DisplayPercentForRenderScale(renderScale, 1.25));
    }),
    ("100 percent zoom is pixel accurate at 150 DPI scale", () =>
    {
        var renderScale = DpiZoomMath.RenderScaleForDisplayPercent(100, 1.5);
        Close(2.0 / 3.0, renderScale);
        Close(100, DpiZoomMath.DisplayPercentForRenderScale(renderScale, 1.5));
    }),
    ("slideshow advances to next image", () => Equal(new SlideshowStep(2, true, false), SlideshowNavigator.Next(1, 4, loop: true))),
    ("slideshow loops at directory end", () => Equal(new SlideshowStep(0, true, true), SlideshowNavigator.Next(3, 4, loop: true))),
    ("slideshow stops at directory end when loop is off", () => Equal(new SlideshowStep(3, false, false), SlideshowNavigator.Next(3, 4, loop: false))),
    ("single image slideshow remains stable", () => Equal(new SlideshowStep(0, false, false), SlideshowNavigator.Next(0, 1, loop: true))),
    ("viewer next wraps from last image to first", () => Equal(0, CyclicImageNavigator.Move(18, 19, 1))),
    ("viewer previous wraps from first image to last", () => Equal(18, CyclicImageNavigator.Move(0, 19, -1))),
    ("viewer single image navigation remains stable", () => Equal(0, CyclicImageNavigator.Move(0, 1, 1))),
    ("viewer empty catalog has no navigation target", () => Equal(-1, CyclicImageNavigator.Move(-1, 0, 1))),
    ("slideshow settings clamp a short interval", () =>
    {
        var normalized = new SlideshowOptions(TimeSpan.FromMilliseconds(100), true, SlideshowTransition.Fade, null).Normalize();
        Close(1, normalized.Interval.TotalSeconds);
    }),
    ("slideshow settings clamp a long interval", () =>
    {
        var normalized = new SlideshowOptions(TimeSpan.FromMinutes(5), false, SlideshowTransition.None, null).Normalize();
        Close(60, normalized.Interval.TotalSeconds);
        True(!normalized.Loop);
        Equal(SlideshowTransition.None, normalized.Transition);
    }),
    ("slideshow settings normalize a music path", () =>
    {
        var normalized = new SlideshowOptions(TimeSpan.FromSeconds(3), true, SlideshowTransition.Fade, ".\\music.mp3").Normalize();
        Equal(Path.GetFullPath(".\\music.mp3"), normalized.BackgroundMusicPath);
    }),
    ("batch resize long edge preserves landscape ratio", () =>
        Equal(new PixelSize(1000, 750), new BatchResizeOptions(true, BatchResizeMode.LongEdge, 1000, 1, false).Calculate(4000, 3000))),
    ("batch resize long edge preserves portrait ratio", () =>
        Equal(new PixelSize(750, 1000), new BatchResizeOptions(true, BatchResizeMode.LongEdge, 1000, 1, false).Calculate(3000, 4000))),
    ("batch resize fit box preserves ratio", () =>
        Equal(new PixelSize(800, 400), new BatchResizeOptions(true, BatchResizeMode.FitBox, 800, 800, false).Calculate(2000, 1000))),
    ("batch resize does not upscale by default", () =>
        Equal(new PixelSize(320, 200), new BatchResizeOptions(true, BatchResizeMode.LongEdge, 1600, 1, false).Calculate(320, 200))),
    ("batch resize exact honors target dimensions", () =>
        Equal(new PixelSize(640, 480), new BatchResizeOptions(true, BatchResizeMode.Exact, 640, 480, true).Calculate(1920, 1080))),
    ("vertical collage preserves width and order", VerifyVerticalCollageLayout),
    ("horizontal collage preserves height and order", VerifyHorizontalCollageLayout),
    ("grid collage centers contained images", VerifyGridCollageLayout),
    ("collage rejects an empty image list", () => Throws<ArgumentException>(() =>
        new ImageCollageLayoutOptions(ImageCollageLayoutMode.Vertical, 1000, 800, 2, 20, 20).Calculate([]))),
    ("collage rejects padding wider than canvas", () => Throws<ArgumentOutOfRangeException>(() =>
        new ImageCollageLayoutOptions(ImageCollageLayoutMode.Vertical, 100, 800, 2, 0, 50).Calculate([new PixelSize(10, 10)]))),
    ("collage rejects a canvas over the pixel budget", () => Throws<ArgumentOutOfRangeException>(() =>
        new ImageCollageLayoutOptions(ImageCollageLayoutMode.Grid, 10000, 10000, 2, 0, 0).Calculate([
            new PixelSize(10, 10), new PixelSize(10, 10)
        ]))),
    ("image print paginates a portrait A4 grid", VerifyImagePrintPortraitGrid),
    ("image print swaps landscape paper dimensions", VerifyImagePrintLandscape),
    ("image print repeats the first photo", VerifyImagePrintRepeatFirst),
    ("image print exposes letter paper dimensions", VerifyImagePrintLetterPaper),
    ("image print rejects an empty source list", () => Throws<ArgumentOutOfRangeException>(() =>
        new ImagePrintLayoutOptions(ImagePrintPaper.A4, ImagePrintOrientation.Portrait, ImagePrintMode.Images, 2, 2, 10, 5, 1).Calculate(0))),
    ("image print rejects margins with no printable area", () => Throws<ArgumentOutOfRangeException>(() =>
        new ImagePrintLayoutOptions(ImagePrintPaper.Photo4X6, ImagePrintOrientation.Portrait, ImagePrintMode.Images, 2, 2, 50, 10, 1).Calculate(1))),
    ("OCR text document composes page headers", VerifyOcrTextHeaders),
    ("OCR text document normalizes newlines", () =>
        Equal("第一行\n第二行", OcrTextDocument.ComposePlainText([new OcrTextPage("scan.png", 1, "  第一行\r\n第二行  ")], false))),
    ("OCR text document counts visible characters", () =>
        Equal(8, OcrTextDocument.CountVisibleCharacters([new OcrTextPage("scan.png", 1, "本地 OCR 123")]))),
    ("OCR text document rejects invalid page numbers", () => Throws<ArgumentOutOfRangeException>(() =>
        OcrTextDocument.ComposePlainText([new OcrTextPage("scan.png", 0, "text")], true))),
    ("OCR table detector reconstructs a four-column table", VerifyOcrTableDetection),
    ("OCR table detector ignores ordinary prose", VerifyOcrTableProseRejection),
    ("OCR candidate selector merges complementary lines", VerifyOcrCandidateLineMerge),
    ("OCR office exporter creates Word and Excel packages", VerifyOcrOfficeExport),
    ("OCR office exporter rejects an empty document", () => Throws<ArgumentException>(() =>
        OcrOfficeExporter.ExportWord(new OcrStructuredDocument([]), Path.Combine(Path.GetTempPath(), "empty-ocr.docx")))),
    ("PDF page manager normalizes rotation", () =>
    {
        Equal(270, PdfPageManagerService.NormalizeRotation(-90));
        Equal(90, PdfPageManagerService.NormalizeRotation(450));
    }),
    ("PDF page manager rejects non-right-angle rotation", () =>
        Throws<ArgumentOutOfRangeException>(() => PdfPageManagerService.NormalizeRotation(45))),
    ("PDF page manager sanitizes split prefix", () => Equal("a_b_", PdfPageManagerService.SanitizeFilePrefix("a:b?"))),
    ("PDF page manager exports, rotates, duplicates, and splits", VerifyPdfPageManagerExport),
    ("PDF document tools normalize compression options", VerifyPdfDocumentToolOptions),
    ("PDF document tools validate markup geometry", VerifyPdfMarkupValidation),
    ("PDF document tools export annotations and raster compression", VerifyPdfDocumentToolsExport),
    ("PDF content tools validate edits and extended markups", VerifyPdfContentEditValidation),
    ("PDF content tools replace text and export extended annotations", VerifyPdfContentEditingAndExtendedAnnotations),
    ("supported extension ignores case", () => True(ImageFileCatalog.IsSupported("photo.JPEG"))),
    ("ICO extension is supported", () => True(ImageFileCatalog.IsSupported("app.ICO"))),
    ("professional fallback extensions are supported", () =>
    {
        True(ImageFileCatalog.IsSupported("layout.PSD"));
        True(ImageFileCatalog.IsSupported("vector.SVG"));
        True(ImageFileCatalog.IsSupported("photo.AVIF"));
        True(ImageFileCatalog.IsSupported("scan.JP2"));
        True(ImageFileCatalog.IsSupported("camera.CR2"));
        True(ImageFileCatalog.IsSupported("phone.HEIC"));
        True(ImageFileCatalog.IsSupported("drawing.EMF"));
        True(ImageFileCatalog.IsSupported("drawing.WMF"));
        True(ImageFileCatalog.IsSupported("legacy.PICT"));
        True(ImageFileCatalog.IsSupported("legacy.PCT"));
        True(ImageFileCatalog.IsSupported("camera.KDC"));
        True(ImageFileCatalog.IsSupported("camera.ARW"));
        True(ImageFileCatalog.IsSupported("camera.CR3"));
        True(ImageFileCatalog.IsSupported("camera.CRW"));
        True(ImageFileCatalog.IsSupported("camera.DCR"));
        True(ImageFileCatalog.IsSupported("camera.DNG"));
        True(ImageFileCatalog.IsSupported("camera.IIQ"));
        True(ImageFileCatalog.IsSupported("camera.MOS"));
        True(ImageFileCatalog.IsSupported("camera.MRW"));
        True(ImageFileCatalog.IsSupported("camera.NEF"));
        True(ImageFileCatalog.IsSupported("camera.NRW"));
        True(ImageFileCatalog.IsSupported("camera.ORF"));
        True(ImageFileCatalog.IsSupported("camera.PEF"));
        True(ImageFileCatalog.IsSupported("camera.RAF"));
        True(ImageFileCatalog.IsSupported("camera.RW2"));
        True(ImageFileCatalog.IsSupported("camera.SR2"));
        True(ImageFileCatalog.IsSupported("camera.SRF"));
        True(ImageFileCatalog.IsSupported("camera.3FR"));
        True(ImageFileCatalog.IsSupported("camera.FFF"));
        True(ImageFileCatalog.IsSupported("camera.MDC"));
        True(ImageFileCatalog.IsSupported("camera.MEF"));
        True(ImageFileCatalog.IsSupported("camera.RAW"));
        True(ImageFileCatalog.IsSupported("camera.STI"));
        foreach (var extension in new[]
        {
            "AAI", "AVS", "CAL", "CALS", "CIN", "DCX", "DPX", "FARBFELD", "FF", "FL32",
            "HRZ", "JPM", "JPS", "JXL", "MAT", "MIFF", "MTV", "OTB", "PAM", "WPG",
            "PHM", "PJPEG", "PTIF", "QOI", "SF3", "SUN", "SVGZ", "TIFF64"
        })
        {
            True(ImageFileCatalog.IsSupported($"modern.{extension}"));
        }
        Equal(102, ImageFileCatalog.SupportedExtensions.Count);
    }),
    ("unsupported extension rejected", () => True(!ImageFileCatalog.IsSupported("document.pdf"))),
    ("screenshot hotkey defaults to Ctrl Alt O", () =>
    {
        True(ScreenshotHotkeyPreferences.Default.Enabled);
        True(ScreenshotHotkeyPreferences.Default.Gesture.IsValid);
        Equal("Ctrl+Alt+O", ScreenshotHotkeyPreferences.Default.Gesture.ToDisplayString());
    }),
    ("screenshot hotkey requires a modifier", () =>
        True(!new ScreenshotHotkeyGesture(GlobalHotkeyModifiers.None, 0x4F).IsValid)),
    ("screenshot hotkey rejects modifier-only combinations", () =>
        True(!new ScreenshotHotkeyGesture(GlobalHotkeyModifiers.Control, 0x11).IsValid)),
    ("invalid screenshot hotkey preferences normalize to defaults", () =>
        Equal(ScreenshotHotkeyPreferences.Default,
            new ScreenshotHotkeyPreferences(false, new ScreenshotHotkeyGesture(GlobalHotkeyModifiers.None, 0)).Normalize())),
    ("screenshot hotkey preferences round trip through JSON", () =>
    {
        var expected = new ScreenshotHotkeyPreferences(
            false,
            new ScreenshotHotkeyGesture(GlobalHotkeyModifiers.Control | GlobalHotkeyModifiers.Shift, 0x58));
        var json = System.Text.Json.JsonSerializer.Serialize(expected);
        Equal(expected, System.Text.Json.JsonSerializer.Deserialize<ScreenshotHotkeyPreferences>(json));
    }),
    ("catalog filters and naturally orders numbered file names", VerifyCatalog),
    ("file drop selects the first openable image or PDF", VerifyFileDropSelection),
    ("file drop rejects missing and unsupported paths", VerifyRejectedFileDropSelection),
    ("file drop expands folders and filters images", VerifyFolderImageDropSelection),
    ("file drop resolves PDFs and removes duplicates", VerifyPdfDropSelection),
    ("save-as copy preserves source and bytes", VerifyCopyAs),
    ("rename preserves extension and moves file", VerifyRename),
    ("rename rejects extension changes", () => Throws<ArgumentException>(() => ImageFileActions.ResolveRenameTarget("photo.png", "photo.jpg"))),
    ("page range defaults to all", () => Sequence([1, 2, 3, 4], PdfPageRange.Parse(null, 4))),
    ("page range supports mixed segments", () => Sequence([1, 3, 5, 6, 7], PdfPageRange.Parse("1,3,5-7", 10))),
    ("page range removes duplicates", () => Sequence([1, 2, 3, 5], PdfPageRange.Parse("1-3,3,5", 10))),
    ("page range supports descending", () => Sequence([5, 4, 3], PdfPageRange.Parse("5-3", 10))),
    ("page range odd reverse", () => Sequence([7, 5, 3, 1], PdfPageRange.Parse("1-8", 8, oddOnly: true, reverse: true))),
    ("page range rejects out of bounds", () => Throws<ArgumentOutOfRangeException>(() => PdfPageRange.Parse("1-11", 10))),
    ("PDF imposition scale modes produce distinct centered placements", VerifyPdfScaleModes),
    ("image PDF rejects an empty image list", () => Throws<ArgumentException>(() =>
        new ImagePdfCompositionService().Compose([], Path.Combine(Path.GetTempPath(), "empty-image-pdf.pdf"), new PdfImpositionOptions()))),
    ("image PDF rejects invalid grid dimensions", () => Throws<ArgumentOutOfRangeException>(() =>
        new ImagePdfCompositionService().Compose(["missing.png"], Path.Combine(Path.GetTempPath(), "invalid-grid.pdf"), new PdfImpositionOptions(Rows: 0))))
};

var failed = 0;
foreach (var test in tests)
{
    try
    {
        test.Run();
        Console.WriteLine($"PASS  {test.Name}");
    }
    catch (Exception error)
    {
        failed++;
        Console.WriteLine($"FAIL  {test.Name}: {error}");
    }
}

Console.WriteLine($"RESULT {tests.Length - failed}/{tests.Length} passed");
return failed == 0 ? 0 : 1;

static void VerifyPdfScaleModes()
{
    var fit = PdfPlacementMath.Calculate(150, 50, 10, 20, 100, 100, false, PdfScaleMode.Fit);
    Close(10, fit.X);
    Close(53.3333333333, fit.Y);
    Close(100, fit.Width);
    Close(33.3333333333, fit.Height);
    True(!fit.RotateClockwise);

    var fill = PdfPlacementMath.Calculate(150, 50, 10, 20, 100, 100, false, PdfScaleMode.Fill);
    Close(-90, fill.X);
    Close(20, fill.Y);
    Close(300, fill.Width);
    Close(100, fill.Height);

    var actual = PdfPlacementMath.Calculate(150, 50, 10, 20, 100, 100, false, PdfScaleMode.ActualSize);
    Close(-15, actual.X);
    Close(45, actual.Y);
    Close(150, actual.Width);
    Close(50, actual.Height);

    var rotated = PdfPlacementMath.Calculate(200, 100, 0, 0, 80, 140, true, PdfScaleMode.Fit);
    True(rotated.RotateClockwise);
    Close(70, rotated.Width);
    Close(140, rotated.Height);
}

static void VerifyZoomAnchor()
{
    var current = new ZoomPanState(1.0, 30, -20);
    const double anchorX = 700;
    const double anchorY = 300;
    const double centerX = 500;
    const double centerY = 400;
    var beforeX = (anchorX - centerX - current.PanX) / current.Zoom;
    var beforeY = (anchorY - centerY - current.PanY) / current.Zoom;
    var next = ViewportMath.ZoomAt(current, 2.5, anchorX, anchorY, centerX, centerY);
    var afterX = (anchorX - centerX - next.PanX) / next.Zoom;
    var afterY = (anchorY - centerY - next.PanY) / next.Zoom;
    Close(beforeX, afterX);
    Close(beforeY, afterY);
}

static void VerifySmallImagePanPreserved()
{
    True(!ViewportMath.CanPan(800, 600, 1, 1000, 800, 0));
    var clamped = ViewportMath.ClampPan(new ZoomPanState(1, 120, -80), 800, 600, 1000, 800, 0);
    Close(120, clamped.PanX);
    Close(-80, clamped.PanY);
    var clampedOver = ViewportMath.ClampPan(new ZoomPanState(1, 900, -700), 800, 600, 1000, 800, 0);
    Close(500, clampedOver.PanX);
    Close(-400, clampedOver.PanY);
}

static void VerifyPanClamp()
{
    True(ViewportMath.CanPan(1600, 1200, 1, 1000, 800, 0));
    var clamped = ViewportMath.ClampPan(new ZoomPanState(1, 900, -700), 1600, 1200, 1000, 800, 0);
    Close(300, clamped.PanX);
    Close(-200, clamped.PanY);
}

static void VerifyRotatedPanClamp()
{
    var clamped = ViewportMath.ClampPan(new ZoomPanState(2, 900, -700), 800, 400, 1000, 800, 90);
    Close(500, clamped.PanX);
    Close(-400, clamped.PanY);
}

static void VerifyOverviewGeometry()
{
    var geometry = OverviewMath.Calculate(1920, 1080, 0, 1, 0, 0, 1000, 800, 150, 100);
    True(geometry.IsVisible);
    Close(0.078125, geometry.Scale);
    Close(0, geometry.ImageLeft);
    Close(7.8125, geometry.ImageTop);
    Close(35.9375, geometry.ViewportLeft);
    Close(18.75, geometry.ViewportTop);
    Close(78.125, geometry.ViewportWidth);
    Close(62.5, geometry.ViewportHeight);
}

static void VerifyOverviewCenterPan()
{
    var state = OverviewMath.PanForOverviewPoint(1920, 1080, 0, 1, 1000, 800, 150, 100, 75, 50);
    Close(0, state.PanX);
    Close(0, state.PanY);
}

static void VerifyOverviewEdgePan()
{
    var state = OverviewMath.PanForOverviewPoint(1920, 1080, 0, 1, 1000, 800, 150, 100, 0, 0);
    Close(460, state.PanX);
    Close(140, state.PanY);
}

static void VerifyCatalog()
{
    var root = Path.Combine(Path.GetTempPath(), $"lgc-viewer-test-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try
    {
        var expectedNames = new[]
        {
            "1-横.jpg",
            "1-竖版.jpg",
            "2-横.jpg",
            "2-竖版.jpg",
            "10-横.jpg",
            "19-横.jpg",
            "19-竖版.jpg",
            "20-横.png",
            "20-竖版.png",
            "21-横.png"
        };
        foreach (var name in expectedNames.Reverse())
        {
            File.WriteAllText(Path.Combine(root, name), string.Empty);
        }

        File.WriteAllText(Path.Combine(root, "ignore.txt"), string.Empty);
        var files = ImageFileCatalog.GetSiblingImages(Path.Combine(root, "20-竖版.png"));
        Equal(expectedNames.Length, files.Count);
        for (var index = 0; index < expectedNames.Length; index++)
        {
            Equal(expectedNames[index], Path.GetFileName(files[index]));
        }

        var selectedIndex = Array.FindIndex(files.ToArray(), path =>
            string.Equals(Path.GetFileName(path), "20-竖版.png", StringComparison.Ordinal));
        Equal("20-横.png", Path.GetFileName(files[selectedIndex - 1]));
        Equal("19-竖版.jpg", Path.GetFileName(files[selectedIndex - 2]));
        Equal("19-横.jpg", Path.GetFileName(files[selectedIndex - 3]));
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

static void VerifyFileDropSelection()
{
    var root = Path.Combine(Path.GetTempPath(), $"lgc-viewer-drop-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try
    {
        var ignored = Path.Combine(root, "ignored.txt");
        var image = Path.Combine(root, "image.PNG");
        var pdf = Path.Combine(root, "document.PDF");
        File.WriteAllText(ignored, "ignored");
        File.WriteAllText(image, "image");
        File.WriteAllText(pdf, "pdf");
        Equal(Path.GetFullPath(image), FileDropSelection.FirstOpenable([ignored, image, pdf]));
        Equal(Path.GetFullPath(pdf), FileDropSelection.FirstOpenable([ignored, pdf]));
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void VerifyRejectedFileDropSelection()
{
    var missing = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.png");
    var unsupported = Path.Combine(Path.GetTempPath(), $"unsupported-{Guid.NewGuid():N}.txt");
    File.WriteAllText(unsupported, "unsupported");
    try
    {
        Equal<string?>(null, FileDropSelection.FirstOpenable([missing, unsupported, null]));
    }
    finally
    {
        File.Delete(unsupported);
    }
}

static void VerifyFolderImageDropSelection()
{
    var directory = Path.Combine(Path.GetTempPath(), "lgc-drop-images-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        var first = Path.Combine(directory, "01-first.png");
        var second = Path.Combine(directory, "02-second.jpg");
        File.WriteAllBytes(first, [1]);
        File.WriteAllBytes(second, [2]);
        File.WriteAllText(Path.Combine(directory, "ignore.txt"), "ignored");
        var resolved = FileDropSelection.ResolveImages([directory, first]);
        Equal(2, resolved.Count);
        Equal(Path.GetFullPath(first), resolved[0]);
        Equal(Path.GetFullPath(second), resolved[1]);
        Equal(Path.GetFullPath(first), FileDropSelection.FirstImage([directory]));
        True(FileDropSelection.HasImageCandidate([directory]));
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static void VerifyPdfDropSelection()
{
    var directory = Path.Combine(Path.GetTempPath(), "lgc-drop-pdf-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        var pdf = Path.Combine(directory, "document.PDF");
        File.WriteAllBytes(pdf, [1]);
        File.WriteAllBytes(Path.Combine(directory, "image.png"), [2]);
        var resolved = FileDropSelection.ResolvePdfs([pdf, directory]);
        Equal(1, resolved.Count);
        Equal(Path.GetFullPath(pdf), resolved[0]);
        Equal(Path.GetFullPath(pdf), FileDropSelection.FirstPdf([directory]));
        True(FileDropSelection.HasPdfCandidate([directory]));
    }
    finally
    {
        Directory.Delete(directory, recursive: true);
    }
}

static void VerifyCopyAs()
{
    var root = Path.Combine(Path.GetTempPath(), $"lgc-viewer-copy-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try
    {
        var source = Path.Combine(root, "source.png");
        var target = Path.Combine(root, "copy.png");
        var payload = new byte[] { 1, 3, 5, 7, 9 };
        File.WriteAllBytes(source, payload);
        ImageFileActions.CopyAs(source, target);
        True(File.Exists(source));
        True(File.ReadAllBytes(target).SequenceEqual(payload));
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void VerifyVerticalCollageLayout()
{
    var result = new ImageCollageLayoutOptions(
        ImageCollageLayoutMode.Vertical, 1000, 700, 2, 20, 50).Calculate([
            new PixelSize(1600, 900),
            new PixelSize(800, 1200)
        ]);
    Equal(1000, result.CanvasWidth);
    Equal(1976, result.CanvasHeight);
    Equal(new ImageCollagePlacement(0, 50, 50, 900, 506), result.Placements[0]);
    Equal(new ImageCollagePlacement(1, 50, 576, 900, 1350), result.Placements[1]);
}

static void VerifyHorizontalCollageLayout()
{
    var result = new ImageCollageLayoutOptions(
        ImageCollageLayoutMode.Horizontal, 1000, 700, 2, 20, 50).Calculate([
            new PixelSize(1600, 900),
            new PixelSize(800, 1200)
        ]);
    Equal(1587, result.CanvasWidth);
    Equal(700, result.CanvasHeight);
    Equal(new ImageCollagePlacement(0, 50, 50, 1067, 600), result.Placements[0]);
    Equal(new ImageCollagePlacement(1, 1137, 50, 400, 600), result.Placements[1]);
}

static void VerifyGridCollageLayout()
{
    var result = new ImageCollageLayoutOptions(
        ImageCollageLayoutMode.Grid, 400, 300, 2, 20, 30).Calculate([
            new PixelSize(1600, 900),
            new PixelSize(600, 1200),
            new PixelSize(800, 800)
        ]);
    Equal(880, result.CanvasWidth);
    Equal(680, result.CanvasHeight);
    Equal(new ImageCollagePlacement(0, 30, 67, 400, 225), result.Placements[0]);
    Equal(new ImageCollagePlacement(1, 575, 30, 150, 300), result.Placements[1]);
    Equal(new ImageCollagePlacement(2, 80, 350, 300, 300), result.Placements[2]);
}

static void VerifyImagePrintPortraitGrid()
{
    var result = new ImagePrintLayoutOptions(
        ImagePrintPaper.A4,
        ImagePrintOrientation.Portrait,
        ImagePrintMode.Images,
        2,
        2,
        10,
        5,
        1).Calculate(5);
    Close(210, result.PaperWidthMillimeters);
    Close(297, result.PaperHeightMillimeters);
    Equal(2, result.PageCount);
    Equal(5, result.Placements.Count);
    Equal(0, result.Placements[0].PageIndex);
    Equal(4, result.Placements[4].SourceIndex);
    Equal(1, result.Placements[4].PageIndex);
    Close(92.5, result.Placements[0].WidthMillimeters);
    Close(136, result.Placements[0].HeightMillimeters);
    Close(107.5, result.Placements[1].XMillimeters);
    Close(151, result.Placements[2].YMillimeters);
}

static void VerifyImagePrintLandscape()
{
    var result = new ImagePrintLayoutOptions(
        ImagePrintPaper.A4,
        ImagePrintOrientation.Landscape,
        ImagePrintMode.Images,
        1,
        1,
        0,
        0,
        1).Calculate(1);
    Close(297, result.PaperWidthMillimeters);
    Close(210, result.PaperHeightMillimeters);
}

static void VerifyImagePrintRepeatFirst()
{
    var result = new ImagePrintLayoutOptions(
        ImagePrintPaper.A4,
        ImagePrintOrientation.Portrait,
        ImagePrintMode.RepeatFirst,
        2,
        3,
        8,
        3,
        8).Calculate(4);
    Equal(2, result.PageCount);
    Equal(8, result.Placements.Count);
    True(result.Placements.All(placement => placement.SourceIndex == 0));
}

static void VerifyImagePrintLetterPaper()
{
    var result = new ImagePrintLayoutOptions(
        ImagePrintPaper.Letter,
        ImagePrintOrientation.Portrait,
        ImagePrintMode.Images,
        1,
        1,
        5,
        0,
        1).Calculate(1);
    Close(215.9, result.PaperWidthMillimeters);
    Close(279.4, result.PaperHeightMillimeters);
}

static void VerifyOcrTextHeaders()
{
    var text = OcrTextDocument.ComposePlainText([
        new OcrTextPage("合同.pdf", 1, "第一页"),
        new OcrTextPage("合同.pdf", 3, "第三页")
    ], true);
    Equal("===== 合同.pdf · 第 1 页 =====\n第一页\n===== 合同.pdf · 第 3 页 =====\n第三页", text.Replace("\r\n", "\n", StringComparison.Ordinal));
}

static void VerifyOcrTableDetection()
{
    var tables = OcrTableDetector.Detect(CreateSyntheticTableTsv(), 1600, 900);
    Equal(1, tables.Count);
    Equal(4, tables[0].ColumnCount);
    Equal(4, tables[0].Rows.Count);
    Equal("PRODUCT", tables[0].Rows[0].Cells[0]);
    Equal("UNIT PRICE", tables[0].Rows[0].Cells[2]);
    Equal("ALPHA PEN", tables[0].Rows[1].Cells[0]);
    Equal("42.00", tables[0].Rows[1].Cells[3]);
    Equal("GAMMA BAG", tables[0].Rows[3].Cells[0]);
}

static void VerifyOcrTableProseRejection()
{
    var builder = new System.Text.StringBuilder("level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n");
    for (var row = 0; row < 5; row++)
    {
        builder.Append($"5\t1\t1\t1\t{row + 1}\t1\t80\t{80 + row * 70}\t900\t40\t95\tThis is an ordinary paragraph line {row + 1}.\n");
    }

    Equal(0, OcrTableDetector.Detect(builder.ToString(), 1600, 900).Count);
}

static void VerifyOcrCandidateLineMerge()
{
    var enhanced = new OcrRecognitionCandidate(
        "enhanced-auto",
        "今日待办\n下楼扔垃圾\n喝水\nRARE\n去看周杰伦演唱会\n去看蔡依林演唱会",
        CreateSimpleOcrTsv([
            (40, "今日待办", 96f),
            (100, "下楼扔垃圾", 94f),
            (145, "喝水", 93f),
            (190, "RARE", 92f),
            (235, "去看周杰伦演唱会", 95f),
            (280, "去看蔡依林演唱会", 95f)
        ]),
        0.94f,
        []);
    var chinese = new OcrRecognitionCandidate(
        "original-single-column-chinese",
        "下楼扔垃圾\n喝水\n去公园遛狗\n去看周杰伦演唱会\n去看蔡依林演唱会",
        CreateSimpleOcrTsv([
            (100, "下楼扔垃圾", 91f),
            (145, "喝水", 90f),
            (190, "去公园遛狗", 88f),
            (235, "去看周杰伦演唱会", 94f),
            (280, "去看蔡依林演唱会", 94f)
        ]),
        0.91f,
        []);

    var selected = OcrRecognitionSelector.Select([enhanced, chinese], 399, 430, mergeComplementaryLines: true);
    True(selected.MergedLines);
    True(selected.Text.Contains("今日待办", StringComparison.Ordinal));
    True(selected.Text.Contains("去公园遛狗", StringComparison.Ordinal));
    True(selected.Text.Contains("去看蔡依林演唱会", StringComparison.Ordinal));
    True(!selected.Text.Contains("RARE", StringComparison.OrdinalIgnoreCase));
}

static string CreateSimpleOcrTsv(IReadOnlyList<(int Top, string Text, float Confidence)> lines)
{
    var builder = new System.Text.StringBuilder("level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n");
    for (var index = 0; index < lines.Count; index++)
    {
        var line = lines[index];
        builder.Append($"5\t1\t{index + 1}\t1\t1\t1\t80\t{line.Top}\t220\t32\t{line.Confidence.ToString(System.Globalization.CultureInfo.InvariantCulture)}\t{line.Text}\n");
    }

    return builder.ToString();
}

static void VerifyOcrOfficeExport()
{
    var root = Path.Combine(Path.GetTempPath(), $"lgc-ocr-office-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try
    {
        var table = OcrTableDetector.Detect(CreateSyntheticTableTsv(), 1600, 900).Single();
        var document = new OcrStructuredDocument([
            new OcrStructuredPage(
                "sales_table.png",
                1,
                "LOCAL SALES TABLE\nPRODUCT QTY UNIT PRICE TOTAL\nALPHA PEN 12 3.50 42.00",
                1600,
                900,
                0.94f,
                [table])
        ]);
        var wordPath = Path.Combine(root, "ocr.docx");
        var excelPath = Path.Combine(root, "ocr.xlsx");
        OcrOfficeExporter.ExportWord(document, wordPath);
        OcrOfficeExporter.ExportExcel(document, excelPath);
        True(File.Exists(wordPath));
        True(File.Exists(excelPath));
        using (var archive = System.IO.Compression.ZipFile.OpenRead(wordPath))
        {
            True(archive.GetEntry("word/document.xml") is not null);
            True(archive.GetEntry("word/styles.xml") is not null);
            var xml = ReadZipText(archive, "word/document.xml");
            True(xml.Contains("ALPHA PEN", StringComparison.Ordinal));
            True(xml.Contains("w:tbl", StringComparison.Ordinal));
            True(xml.Contains("11906", StringComparison.Ordinal));
        }

        using (var archive = System.IO.Compression.ZipFile.OpenRead(excelPath))
        {
            True(archive.GetEntry("xl/workbook.xml") is not null);
            True(archive.GetEntry("xl/styles.xml") is not null);
            True(archive.GetEntry("xl/worksheets/sheet3.xml") is not null);
            var workbookXml = ReadZipText(archive, "xl/workbook.xml");
            True(workbookXml.Contains("识别摘要", StringComparison.Ordinal));
            True(workbookXml.Contains("P001_表01", StringComparison.Ordinal));
            var tableXml = ReadZipText(archive, "xl/worksheets/sheet3.xml");
            True(tableXml.Contains("ALPHA PEN", StringComparison.Ordinal));
            True(tableXml.Contains("autoFilter", StringComparison.Ordinal));
            True(tableXml.Contains("state=\"frozen\"", StringComparison.Ordinal));
        }
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static string CreateSyntheticTableTsv()
{
    var builder = new System.Text.StringBuilder("level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n");
    var rows = new[]
    {
        new[] { new[] { "PRODUCT", "" }, new[] { "QTY", "" }, new[] { "UNIT", "PRICE" }, new[] { "TOTAL", "" } },
        new[] { new[] { "ALPHA", "PEN" }, new[] { "12", "" }, new[] { "3.50", "" }, new[] { "42.00", "" } },
        new[] { new[] { "BETA", "BOOK" }, new[] { "5", "" }, new[] { "18.00", "" }, new[] { "90.00", "" } },
        new[] { new[] { "GAMMA", "BAG" }, new[] { "2", "" }, new[] { "45.00", "" }, new[] { "90.00", "" } }
    };
    var columnLefts = new[] { 100, 580, 880, 1230 };
    var wordNumber = 1;
    for (var row = 0; row < rows.Length; row++)
    {
        for (var column = 0; column < rows[row].Length; column++)
        {
            var left = columnLefts[column];
            foreach (var word in rows[row][column].Where(value => value.Length > 0))
            {
                var width = Math.Max(45, word.Length * 19);
                builder.Append($"5\t1\t1\t1\t{row + 1}\t{wordNumber++}\t{left}\t{100 + row * 115}\t{width}\t40\t96\t{word}\n");
                left += width + 18;
            }
        }
    }

    return builder.ToString();
}

static string ReadZipText(System.IO.Compression.ZipArchive archive, string entryName)
{
    using var stream = archive.GetEntry(entryName)!.Open();
    using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
    return reader.ReadToEnd();
}

static void VerifyPdfPageManagerExport()
{
    var root = Path.Combine(Path.GetTempPath(), $"lgc-pdf-manager-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try
    {
        var sourcePath = Path.Combine(root, "source.pdf");
        using (var source = new PdfSharp.Pdf.PdfDocument())
        {
            for (var index = 0; index < 3; index++)
            {
                var page = source.AddPage();
                page.Width = PdfSharp.Drawing.XUnit.FromPoint(400 + index * 10);
                page.Height = PdfSharp.Drawing.XUnit.FromPoint(600 + index * 10);
            }
            source.Save(sourcePath);
        }

        var sourceHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sourcePath)));
        var plan = new[]
        {
            new PdfManagedPage(sourcePath, 3, 90),
            new PdfManagedPage(sourcePath, 1),
            new PdfManagedPage(sourcePath, 1, 180)
        };
        var service = new PdfPageManagerService();
        var outputPath = Path.Combine(root, "managed.pdf");
        var result = service.Export(plan, outputPath);
        Equal(1, result.SourceDocumentCount);
        Equal(3, result.OutputPageCount);
        using (var output = PdfSharp.Pdf.IO.PdfReader.Open(outputPath, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
        {
            Equal(3, output.PageCount);
            Close(420, output.Pages[0].Width.Point);
            Equal(90, output.Pages[0].Rotate);
            Close(400, output.Pages[1].Width.Point);
            Equal(0, output.Pages[1].Rotate);
            Equal(180, output.Pages[2].Rotate);
        }

        var split = service.Split(plan.Take(2).ToArray(), Path.Combine(root, "split"), "part:test");
        Equal(2, split.OutputPaths.Count);
        True(split.OutputPaths.All(File.Exists));
        using var splitFirst = PdfSharp.Pdf.IO.PdfReader.Open(split.OutputPaths[0], PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        Equal(1, splitFirst.PageCount);
        Equal(90, splitFirst.Pages[0].Rotate);
        Equal(sourceHash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sourcePath))));
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void VerifyPdfDocumentToolOptions()
{
    var balanced = PdfDocumentToolService.NormalizeOptions(new PdfCompressionOptions(PdfCompressionMode.Balanced, 0, 0));
    Equal(150, balanced.Dpi);
    Equal(72, balanced.JpegQuality);
    var small = PdfDocumentToolService.NormalizeOptions(new PdfCompressionOptions(PdfCompressionMode.SmallSize, 0, 0, true));
    Equal(110, small.Dpi);
    Equal(52, small.JpegQuality);
    True(small.Grayscale);
    Throws<ArgumentOutOfRangeException>(() =>
        PdfDocumentToolService.NormalizeOptions(new PdfCompressionOptions(PdfCompressionMode.Balanced, 400, 70)));
}

static void VerifyPdfMarkupValidation()
{
    var normalized = PdfDocumentToolService.NormalizeMarkup(
        new PdfMarkup(1, PdfMarkupKind.Highlight, 0.1, 0.2, 0.5, 0.1, ColorHex: "#FFD54F"),
        2);
    Equal(1, normalized.PageNumber);
    Close(0.5, normalized.WidthRatio);
    Throws<ArgumentOutOfRangeException>(() => PdfDocumentToolService.NormalizeMarkup(
        new PdfMarkup(3, PdfMarkupKind.Note, 0.1, 0.1, 0.1, 0.1),
        2));
    Throws<ArgumentOutOfRangeException>(() => PdfDocumentToolService.NormalizeMarkup(
        new PdfMarkup(1, PdfMarkupKind.Rectangle, 0.8, 0.1, 0.3, 0.2),
        2));
}

static void VerifyPdfContentEditValidation()
{
    var edit = PdfDocumentToolService.NormalizeTextEdit(
        new PdfTextEdit(2, "ORIGINAL", "REPLACED", ReplaceAll: true, CaseSensitive: false),
        3);
    Equal(2, edit.PageNumber);
    True(edit.ReplaceAll);
    True(!edit.CaseSensitive);
    Throws<ArgumentException>(() => PdfDocumentToolService.NormalizeTextEdit(new PdfTextEdit(1, ""), 2));
    Throws<ArgumentOutOfRangeException>(() => PdfDocumentToolService.NormalizeTextEdit(new PdfTextEdit(3, "x"), 2));

    var path = PdfDocumentToolService.ParseNormalizedPath("0,0;0.5,1;1,0.25");
    Equal(3, path.Count);
    Close(0.5, path[1].X);
    Close(1, path[1].Y);
    Throws<FormatException>(() => PdfDocumentToolService.ParseNormalizedPath("0,0"));
    Throws<FormatException>(() => PdfDocumentToolService.ParseNormalizedPath("0,0;1.2,1"));
    Throws<ArgumentException>(() => PdfDocumentToolService.NormalizeMarkup(
        new PdfMarkup(1, PdfMarkupKind.Link, 0.1, 0.1, 0.2, 0.1, LinkTarget: "relative-link"),
        1));
}

static void VerifyPdfContentEditingAndExtendedAnnotations()
{
    var root = Path.Combine(Path.GetTempPath(), $"lgc-pdf-content-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try
    {
        var sourcePath = Path.Combine(root, "source.pdf");
        using (var source = new PdfSharp.Pdf.PdfDocument())
        {
            var page = source.AddPage();
            page.Width = PdfSharp.Drawing.XUnit.FromPoint(500);
            page.Height = PdfSharp.Drawing.XUnit.FromPoint(700);
            var font = new PdfSharp.Pdf.PdfDictionary(source);
            font.Elements.SetName("/Type", "/Font");
            font.Elements.SetName("/Subtype", "/Type1");
            font.Elements.SetName("/BaseFont", "/Helvetica");
            font.Elements.SetName("/Encoding", "/WinAnsiEncoding");
            source.Internals.AddObject(font);
            var fonts = new PdfSharp.Pdf.PdfDictionary(source);
            fonts.Elements["/F1"] = font.Reference!;
            var resources = new PdfSharp.Pdf.PdfDictionary(source);
            resources.Elements["/Font"] = fonts;
            page.Elements["/Resources"] = resources;
            page.Contents.ReplaceContent(PdfSharp.Pdf.Content.ContentReader.ReadContent(
                System.Text.Encoding.ASCII.GetBytes(
                    "q 0.11 0.20 0.27 RG 30 40 440 620 re S Q BT /F1 16 Tf 50 640 Td (STREAM-TOKEN-OLD) Tj ET")));
            source.Save(sourcePath);
        }

        var service = new PdfDocumentToolService();
        var badgePath = Path.Combine(root, "badge.png");
        File.WriteAllBytes(
            badgePath,
            Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
        var markups = new[]
        {
            new PdfMarkup(1, PdfMarkupKind.Underline, 0.08, 0.20, 0.34, 0.04, ColorHex: "#168CE3", Opacity: 0.9),
            new PdfMarkup(1, PdfMarkupKind.Strikeout, 0.08, 0.27, 0.34, 0.04, ColorHex: "#E5484D", Opacity: 0.9),
            new PdfMarkup(1, PdfMarkupKind.Squiggly, 0.08, 0.34, 0.34, 0.04, ColorHex: "#12A88A", Opacity: 0.9),
            new PdfMarkup(1, PdfMarkupKind.Freehand, 0.08, 0.42, 0.36, 0.12, "INK", "#168CE3", 0.9, 2.5, PathData: "0,0.8;0.2,0.1;0.4,0.7;0.65,0.2;1,0.55"),
            new PdfMarkup(1, PdfMarkupKind.Stamp, 0.55, 0.18, 0.25, 0.09, "APPROVED", "#E5484D", 0.9, 3, 16),
            new PdfMarkup(1, PdfMarkupKind.Whiteout, 0.55, 0.31, 0.25, 0.08),
            new PdfMarkup(1, PdfMarkupKind.ContentText, 0.55, 0.31, 0.25, 0.08, "NEW CONTENT", "#1C3344", 1, 1, 13),
            new PdfMarkup(1, PdfMarkupKind.Image, 0.55, 0.43, 0.2, 0.13, AssetPath: badgePath),
            new PdfMarkup(1, PdfMarkupKind.Link, 0.55, 0.60, 0.3, 0.06, "LOCAL LINK", "#168CE3", 1, 1, 12, LinkTarget: "mailto:offline@example.invalid")
        };
        var outputPath = Path.Combine(root, "content-edited.pdf");
        var result = service.Export(
            sourcePath,
            outputPath,
            markups,
            new PdfCompressionOptions(),
            null,
            [new PdfTextEdit(1, "STREAM-TOKEN-OLD", "STREAM-TOKEN-NEW")]);
        Equal(1, result.PageCount);
        Equal(9, result.MarkupCount);
        Equal(1, result.TextEditCount);
        Equal(1, result.TextReplacementCount);
        True(result.SourcePreserved);

        using (var output = PdfSharp.Pdf.IO.PdfReader.Open(outputPath, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify))
        {
            var subtypes = Enumerable.Range(0, output.Pages[0].Annotations.Count)
                .Select(index => output.Pages[0].Annotations[index].Elements.GetName("/Subtype"))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var subtype in new[] { "/Underline", "/StrikeOut", "/Squiggly", "/Ink", "/Stamp", "/Link" })
            {
                True(subtypes.Contains(subtype));
            }
        }

        var existing = service.ReadEditableAnnotations(outputPath);
        True(existing.Count >= 6);
        var underline = existing.Single(item => item.Subtype == "/Underline");
        var strikeout = existing.Single(item => item.Subtype == "/StrikeOut");
        var editedAnnotationPath = Path.Combine(root, "existing-annotations-edited.pdf");
        var editedUnderline = underline.Markup with
        {
            XRatio = 0.18,
            YRatio = 0.16,
            WidthRatio = 0.42,
            HeightRatio = 0.055,
            Text = "RELOADED-UNDERLINE",
            ColorHex = "#12A88A",
            Opacity = 0.72
        };
        service.Export(
            outputPath,
            editedAnnotationPath,
            [],
            new PdfCompressionOptions(),
            null,
            null,
            [
                new PdfExistingAnnotationChange(underline.PageNumber, underline.AnnotationIndex, underline.Subtype, editedUnderline),
                new PdfExistingAnnotationChange(strikeout.PageNumber, strikeout.AnnotationIndex, strikeout.Subtype, strikeout.Markup, Delete: true)
            ]);
        var reopened = service.ReadEditableAnnotations(editedAnnotationPath);
        True(reopened.All(item => item.Subtype != "/StrikeOut"));
        var reopenedUnderline = reopened.Single(item => item.Subtype == "/Underline");
        Equal("RELOADED-UNDERLINE", reopenedUnderline.Markup.Text);
        True(Math.Abs(reopenedUnderline.Markup.XRatio - 0.18) < 0.002);
        Equal("#12A88A", reopenedUnderline.Markup.ColorHex);

        var deletedPath = Path.Combine(root, "content-deleted.pdf");
        var deleted = service.Export(
            outputPath,
            deletedPath,
            [],
            new PdfCompressionOptions(),
            null,
            [new PdfTextEdit(1, "STREAM-TOKEN-NEW", "")]);
        Equal(1, deleted.TextReplacementCount);
        Throws<InvalidOperationException>(() => service.Export(
            outputPath,
            Path.Combine(root, "missing.pdf"),
            [],
            new PdfCompressionOptions(),
            null,
            [new PdfTextEdit(1, "TOKEN-DOES-NOT-EXIST", "x")]));
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void VerifyPdfDocumentToolsExport()
{
    var root = Path.Combine(Path.GetTempPath(), $"lgc-pdf-tools-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try
    {
        var sourcePath = Path.Combine(root, "source.pdf");
        using (var source = new PdfSharp.Pdf.PdfDocument())
        {
            for (var index = 0; index < 2; index++)
            {
                var page = source.AddPage();
                page.Width = PdfSharp.Drawing.XUnit.FromPoint(420);
                page.Height = PdfSharp.Drawing.XUnit.FromPoint(600);
                using var graphics = PdfSharp.Drawing.XGraphics.FromPdfPage(page);
                graphics.DrawRectangle(PdfSharp.Drawing.XPens.DarkBlue, 40 + index * 10, 50, 260, 160);
            }
            source.Save(sourcePath);
        }

        var sourceHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sourcePath)));
        var markups = new[]
        {
            new PdfMarkup(1, PdfMarkupKind.Highlight, 0.1, 0.1, 0.45, 0.08, ColorHex: "#FFD54F"),
            new PdfMarkup(1, PdfMarkupKind.Rectangle, 0.12, 0.25, 0.5, 0.22, ColorHex: "#E5484D", Opacity: 0.9),
            new PdfMarkup(1, PdfMarkupKind.Text, 0.15, 0.52, 0.55, 0.18, "本地 PDF 批注", "#168CE3", 0.9),
            new PdfMarkup(2, PdfMarkupKind.Note, 0.72, 0.12, 0.08, 0.08, "离线便签", "#FFD54F", 0.95)
        };
        var service = new PdfDocumentToolService();
        var losslessPath = Path.Combine(root, "annotated.pdf");
        var lossless = service.Export(sourcePath, losslessPath, markups, new PdfCompressionOptions(), null);
        Equal(2, lossless.PageCount);
        Equal(4, lossless.MarkupCount);
        True(lossless.PreservedVectorContent);
        True(lossless.SourcePreserved);
        using (var output = PdfSharp.Pdf.IO.PdfReader.Open(losslessPath, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify))
        {
            Equal(2, output.PageCount);
            Equal(1, output.Pages[1].Annotations.Count);
            True(output.Pages[1].Annotations[0].Contents.Contains("离线便签", StringComparison.Ordinal));
        }

        var smallPath = Path.Combine(root, "small.pdf");
        var small = service.Export(
            sourcePath,
            smallPath,
            markups,
            new PdfCompressionOptions(PdfCompressionMode.SmallSize, 96, 45, true),
            null);
        Equal(2, small.PageCount);
        True(!small.PreservedVectorContent);
        True(small.SourcePreserved);
        True(File.Exists(smallPath) && new FileInfo(smallPath).Length > 0);
        Equal(sourceHash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(sourcePath))));
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void VerifyRename()
{
    var root = Path.Combine(Path.GetTempPath(), $"lgc-viewer-rename-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try
    {
        var source = Path.Combine(root, "before.PNG");
        File.WriteAllText(source, "payload");
        var target = ImageFileActions.Rename(source, "after");
        Equal("after.PNG", Path.GetFileName(target));
        True(!File.Exists(source));
        Equal("payload", File.ReadAllText(target));
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void Close(double expected, double actual, double tolerance = 0.000001)
{
    if (Math.Abs(expected - actual) > tolerance)
    {
        throw new InvalidOperationException($"expected {expected}, got {actual}");
    }
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"expected {expected}, got {actual}");
    }
}

static void True(bool condition)
{
    if (!condition)
    {
        throw new InvalidOperationException("condition was false");
    }
}

static void Sequence(IReadOnlyList<int> expected, IReadOnlyList<int> actual)
{
    if (!expected.SequenceEqual(actual))
    {
        throw new InvalidOperationException($"expected [{string.Join(',', expected)}], got [{string.Join(',', actual)}]");
    }
}

static void Throws<TException>(Action action)
    where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException($"expected {typeof(TException).Name}");
}
