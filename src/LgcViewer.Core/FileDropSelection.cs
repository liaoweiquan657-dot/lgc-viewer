namespace LgcViewer.Core;

public static class FileDropSelection
{
    private const int MaximumResolvedFiles = 10000;

    public static bool IsOpenable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        return ImageFileCatalog.IsSupported(path)
            || string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);
    }

    public static string? FirstOpenable(IEnumerable<string?> paths)
    {
        return ResolveOpenable(paths).FirstOrDefault();
    }

    public static string? FirstImage(IEnumerable<string?> paths) =>
        ResolveImages(paths).FirstOrDefault();

    public static string? FirstPdf(IEnumerable<string?> paths) =>
        ResolvePdfs(paths).FirstOrDefault();

    public static IReadOnlyList<string> ResolveOpenable(IEnumerable<string?> paths) =>
        Resolve(paths, path => ImageFileCatalog.IsSupported(path) || IsPdf(path));

    public static IReadOnlyList<string> ResolveImages(IEnumerable<string?> paths) =>
        Resolve(paths, ImageFileCatalog.IsSupported);

    public static IReadOnlyList<string> ResolvePdfs(IEnumerable<string?> paths) =>
        Resolve(paths, IsPdf);

    public static bool HasImageCandidate(IEnumerable<string?> paths) =>
        HasCandidate(paths, ImageFileCatalog.IsSupported);

    public static bool HasPdfCandidate(IEnumerable<string?> paths) =>
        HasCandidate(paths, IsPdf);

    public static bool HasOpenableCandidate(IEnumerable<string?> paths) =>
        HasCandidate(paths, path => ImageFileCatalog.IsSupported(path) || IsPdf(path));

    private static IReadOnlyList<string> Resolve(
        IEnumerable<string?> paths,
        Func<string, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(predicate);
        var resolved = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            if (File.Exists(rawPath))
            {
                AddIfAccepted(rawPath);
            }
            else if (Directory.Exists(rawPath))
            {
                foreach (var candidate in EnumerateTopLevelFiles(rawPath))
                {
                    AddIfAccepted(candidate);
                    if (resolved.Count >= MaximumResolvedFiles) return resolved;
                }
            }
            if (resolved.Count >= MaximumResolvedFiles) break;
        }
        return resolved;

        void AddIfAccepted(string candidate)
        {
            if (!predicate(candidate)) return;
            var fullPath = Path.GetFullPath(candidate);
            if (seen.Add(fullPath)) resolved.Add(fullPath);
        }
    }

    private static bool HasCandidate(IEnumerable<string?> paths, Func<string, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(predicate);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (File.Exists(path) && predicate(path)) return true;
            // A folder is accepted at drag-over time without enumerating it on
            // every mouse movement. Drop-time resolution performs the filtering.
            if (Directory.Exists(path)) return true;
        }
        return false;
    }

    private static IEnumerable<string> EnumerateTopLevelFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                .OrderBy(path => Path.GetFileName(path) ?? string.Empty, NaturalStringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static bool IsPdf(string path) =>
        string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);
}
