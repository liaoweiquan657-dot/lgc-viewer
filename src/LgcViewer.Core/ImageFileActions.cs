namespace LgcViewer.Core;

public static class ImageFileActions
{
    public static void CopyAs(string sourcePath, string targetPath, bool overwrite = false)
    {
        var source = Path.GetFullPath(sourcePath);
        var target = Path.GetFullPath(targetPath);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Source and target must be different files.");
        }

        var targetDirectory = Path.GetDirectoryName(target);
        if (string.IsNullOrWhiteSpace(targetDirectory) || !Directory.Exists(targetDirectory))
        {
            throw new DirectoryNotFoundException("The target directory does not exist.");
        }

        File.Copy(source, target, overwrite);
    }

    public static string ResolveRenameTarget(string currentPath, string requestedFileName)
    {
        var current = Path.GetFullPath(currentPath);
        var name = requestedFileName.Trim();
        if (string.IsNullOrWhiteSpace(name) || !string.Equals(name, Path.GetFileName(name), StringComparison.Ordinal))
        {
            throw new ArgumentException("The new name must be a file name without a directory.", nameof(requestedFileName));
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("The new name contains invalid file-name characters.", nameof(requestedFileName));
        }

        var currentExtension = Path.GetExtension(current);
        var requestedExtension = Path.GetExtension(name);
        if (string.IsNullOrEmpty(requestedExtension))
        {
            name += currentExtension;
        }
        else if (!string.Equals(requestedExtension, currentExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Renaming must preserve the original file extension.", nameof(requestedFileName));
        }

        var directory = Path.GetDirectoryName(current)
            ?? throw new DirectoryNotFoundException("The source directory could not be resolved.");
        var target = Path.GetFullPath(Path.Combine(directory, name));
        if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The new file name is unchanged.");
        }

        return target;
    }

    public static string Rename(string currentPath, string requestedFileName)
    {
        var current = Path.GetFullPath(currentPath);
        var target = ResolveRenameTarget(current, requestedFileName);
        if (File.Exists(target))
        {
            throw new IOException("A file with the requested name already exists.");
        }

        File.Move(current, target);
        return target;
    }
}
