namespace LgcViewer.Pdf;

public enum PdfPaperSize
{
    A4,
    A3,
    Letter
}

public enum PdfOrientation
{
    Portrait,
    Landscape
}

public enum PdfScaleMode
{
    Fit,
    Fill,
    ActualSize
}

public sealed record PdfImpositionOptions(
    int Rows = 2,
    int Columns = 2,
    PdfPaperSize PaperSize = PdfPaperSize.A4,
    PdfOrientation Orientation = PdfOrientation.Landscape,
    double MarginMillimeters = 8,
    double GutterMillimeters = 4,
    bool AutoRotate = true,
    PdfScaleMode ScaleMode = PdfScaleMode.Fit);

public sealed record PdfImpositionResult(
    string OutputPath,
    int SourcePageCount,
    int SelectedPageCount,
    int OutputPageCount);

public sealed record ImagePdfCompositionResult(
    string OutputPath,
    int SourceImageCount,
    int OutputPageCount);

public sealed record PdfManagedPage(
    string SourcePath,
    int SourcePageNumber,
    int Rotation = 0,
    string? Password = null);

public sealed record PdfPageManagementResult(
    string OutputPath,
    int SourceDocumentCount,
    int OutputPageCount);

public sealed record PdfSplitResult(
    string OutputDirectory,
    IReadOnlyList<string> OutputPaths);

public enum PdfMarkupKind
{
    Highlight,
    Underline,
    Strikeout,
    Squiggly,
    Freehand,
    Rectangle,
    Text,
    Note,
    Stamp,
    Whiteout,
    ContentText,
    Image,
    Link
}

public sealed record PdfMarkup(
    int PageNumber,
    PdfMarkupKind Kind,
    double XRatio,
    double YRatio,
    double WidthRatio,
    double HeightRatio,
    string Text = "",
    string ColorHex = "#FFD54F",
    double Opacity = 0.45,
    double StrokeWidth = 2,
    double FontSize = 14,
    string AssetPath = "",
    string LinkTarget = "",
    string PathData = "");

public sealed record PdfExistingAnnotation(
    int PageNumber,
    int AnnotationIndex,
    string Subtype,
    PdfMarkup Markup,
    string Author = "",
    string Subject = "");

public sealed record PdfExistingAnnotationChange(
    int PageNumber,
    int AnnotationIndex,
    string Subtype,
    PdfMarkup Markup,
    bool Delete = false);

public sealed record PdfTextEdit(
    int PageNumber,
    string SearchText,
    string ReplacementText = "",
    bool ReplaceAll = false,
    bool CaseSensitive = true);

public enum PdfCompressionMode
{
    Lossless,
    Balanced,
    SmallSize
}

public sealed record PdfCompressionOptions(
    PdfCompressionMode Mode = PdfCompressionMode.Lossless,
    int Dpi = 150,
    int JpegQuality = 75,
    bool Grayscale = false);

public sealed record PdfDocumentToolResult(
    string OutputPath,
    int PageCount,
    int MarkupCount,
    PdfCompressionMode CompressionMode,
    long SourceBytes,
    long OutputBytes,
    bool PreservedVectorContent,
    bool SourcePreserved,
    int TextEditCount = 0,
    int TextReplacementCount = 0);

public sealed record RenderedPdfPage(
    int Width,
    int Height,
    byte[] BgraPixels);
