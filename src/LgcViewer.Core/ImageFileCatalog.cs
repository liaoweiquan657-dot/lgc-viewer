namespace LgcViewer.Core;

public static class ImageFileCatalog
{
    private static readonly string[] SupportedExtensionValues =
    {
        ".3fr", ".aai", ".ai", ".arw", ".avif", ".avs", ".bmp", ".cal", ".cals", ".cin", ".cr2",
        ".cr3", ".crw", ".cur", ".dcr", ".dcx", ".dds", ".dib", ".dng", ".dpx", ".emf",
        ".exr", ".farbfeld", ".ff", ".fff", ".fl32", ".g3", ".gif", ".hdr", ".heic", ".hrz",
        ".ico", ".iiq", ".j2c", ".j2k", ".jfif", ".jng", ".jp2", ".jpc", ".jpe", ".jpeg",
        ".jpg", ".jpm", ".jps", ".jxl", ".kdc", ".mat", ".mdc", ".mef", ".miff", ".mng",
        ".mos", ".mrw", ".mtv", ".nef", ".nrw", ".orf", ".otb", ".pam", ".pbm", ".pcd",
        ".pct", ".pcx", ".pef", ".pfm", ".pgm", ".pgx", ".phm", ".pict", ".pjpeg", ".png",
        ".pnm", ".ppm", ".psb", ".psd", ".ptif", ".qoi", ".raf", ".ras", ".raw", ".rw2",
        ".sf3", ".sgi", ".sr2", ".srf", ".sti", ".sun", ".svg", ".svgz", ".targa", ".tga",
        ".tif", ".tiff", ".tiff64", ".wap", ".wbm", ".wbmp", ".webp", ".wmf", ".wpg", ".xbm",
        ".xpm"
    };

    private static readonly HashSet<string> SupportedExtensionSet =
        new(SupportedExtensionValues, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> SupportedExtensions => SupportedExtensionValues;

    public static string OpenDialogPattern { get; } =
        string.Join(';', SupportedExtensionValues.Select(extension => $"*{extension}"));

    public static bool IsSupported(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return SupportedExtensionSet.Contains(Path.GetExtension(path));
    }

    public static IReadOnlyList<string> GetSiblingImages(string selectedPath)
    {
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return [];
        }

        var fullPath = Path.GetFullPath(selectedPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (directory is null || !Directory.Exists(directory))
        {
            return [];
        }

        return Directory
            .EnumerateFiles(directory)
            .Where(IsSupported)
            .OrderBy(path => Path.GetFileName(path) ?? string.Empty, NaturalStringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }
}
