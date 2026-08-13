using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using LgcViewer.Core;

namespace LgcViewer.App;

internal static class FileDropContractVerifier
{
    public static async Task VerifyAndWriteAsync(Window window, string validPath, string reportPath)
    {
        var fullPath = Path.GetFullPath(validPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("File-drop QA source was not found.", fullPath);
        }
        if (window is ImageEditorWindow editorToPrepare) await editorToPrepare.PrepareQaAsync();
        if (window is PdfImpositionWindow impositionToPrepare) await impositionToPrepare.PrepareQaAsync();
        var directory = Path.GetDirectoryName(fullPath)!;
        var unsupported = typeof(FileDropContractVerifier).Assembly.Location;
        var fileEffect = RaiseDragOver(window, [fullPath]);
        var directoryEffect = RaiseDragOver(window, [directory]);
        var unsupportedAcceptedByResolver = AcceptsPdfOnly(window)
            ? FileDropSelection.HasPdfCandidate([unsupported])
            : window is MainWindow or LocalOcrWindow
                ? FileDropSelection.HasOpenableCandidate([unsupported])
                : FileDropSelection.HasImageCandidate([unsupported]);
        if (!window.AllowDrop
            || fileEffect != DragDropEffects.Copy
            || directoryEffect != DragDropEffects.Copy
            || unsupportedAcceptedByResolver)
        {
            throw new InvalidOperationException(
                $"File-drop contract failed for {window.GetType().Name}: " +
                $"AllowDrop={window.AllowDrop}, file={fileEffect}, directory={directoryEffect}, unsupportedResolved={unsupportedAcceptedByResolver}.");
        }

        bool? successfulDropLoadVerified = null;
        if (window is ImageEditorWindow editor)
        {
            var replacement = FileDropSelection.ResolveImages([directory])
                .FirstOrDefault(path => !string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Image-editor drop QA needs a second supported image in the source folder.");
            var before = editor.QaSuccessfulDropLoadCount;
            RaiseDrop(window, [replacement]);
            successfulDropLoadVerified = await WaitUntilAsync(() => editor.QaSuccessfulDropLoadCount > before);
        }
        else if (window is PdfImpositionWindow imposition)
        {
            var before = imposition.QaSuccessfulDropLoadCount;
            RaiseDrop(window, [fullPath]);
            successfulDropLoadVerified = await WaitUntilAsync(() => imposition.QaSuccessfulDropLoadCount > before);
        }
        if (successfulDropLoadVerified is false)
        {
            throw new InvalidOperationException($"The Drop handler did not finish loading a source for {window.GetType().Name}.");
        }

        var report = new
        {
            status = "passed",
            window = window.GetType().Name,
            allowDrop = window.AllowDrop,
            validFile = fullPath,
            validFileEffect = fileEffect.ToString(),
            directory,
            directoryEffect = directoryEffect.ToString(),
            unsupportedFile = unsupported,
            unsupportedAcceptedByResolver,
            successfulDropLoadVerified,
            sourcePreserved = File.Exists(fullPath),
            offline = true
        };
        var output = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static bool AcceptsPdfOnly(Window window) => window is
        PdfReaderWindow or PdfImpositionWindow or PdfPageManagerWindow or PdfDocumentToolsWindow;

    private static DragDropEffects RaiseDragOver(Window window, string[] paths)
    {
        var data = new DataObject(DataFormats.FileDrop, paths);
        var preview = CreateDragEventArgs(data, window);
        preview.RoutedEvent = DragDrop.PreviewDragOverEvent;
        preview.Source = window;
        window.RaiseEvent(preview);
        if (preview.Effects == DragDropEffects.Copy) return preview.Effects;

        var bubbling = CreateDragEventArgs(data, window);
        bubbling.RoutedEvent = DragDrop.DragOverEvent;
        bubbling.Source = window;
        window.RaiseEvent(bubbling);
        return bubbling.Effects;
    }

    private static void RaiseDrop(Window window, string[] paths)
    {
        var args = CreateDragEventArgs(new DataObject(DataFormats.FileDrop, paths), window);
        args.RoutedEvent = DragDrop.DropEvent;
        args.Source = window;
        window.RaiseEvent(args);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (predicate()) return true;
            await Task.Delay(50);
        }
        return predicate();
    }

    private static DragEventArgs CreateDragEventArgs(IDataObject data, Window window)
    {
        return (DragEventArgs)(Activator.CreateInstance(
            typeof(DragEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            args: [data, DragDropKeyStates.None, DragDropEffects.Copy, window, new Point(10, 10)],
            culture: null)
            ?? throw new InvalidOperationException("Unable to create the WPF drag-event QA argument."));
    }
}
