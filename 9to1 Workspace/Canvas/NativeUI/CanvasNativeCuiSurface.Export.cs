using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Haven.Application;
using HavenOS.Home.NativeUI;

namespace HavenOS.Apps.Canvas;

public sealed partial class CanvasNativeCuiSurface
{
    private bool _exporting;

    private async Task ExportDrawingAsync(CanvasWorkspaceCommand command, CancellationToken token)
    {
        var surface = TopLevel.GetTopLevel(this);
        if (_document is not { } document || surface?.StorageProvider is not { CanSave: true } storage)
        {
            _bindings?.ShowNotice("Choose a window that can save files.");
            return;
        }
        bool Current() => !_disposed && _available && !_draftLocked && !HasDraft && !IsDrawing &&
            !token.IsCancellationRequested && ReferenceEquals(_document, document) &&
            document.Identity == (command.ArtifactId, command.BaseRevisionId);
        var (extension, label) = command.Format switch
        {
            CanvasExportFormat.Canvas => ("9to1c", "Canvas drawing"),
            CanvasExportFormat.Rnote => ("rnote", "Rnote drawing"),
            CanvasExportFormat.Pdf => ("pdf", "PDF document"),
            CanvasExportFormat.Svg => ("svg", "SVG drawing"),
            CanvasExportFormat.Png => ("png", "PNG image"),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
        _exporting = true;
        _bindings?.RefreshAvailability();
        try
        {
            var name = document.Snapshot.DisplayName;
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) name = "Canvas";
            using var folder = await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Documents);
            if (!Current()) return;
            using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export " + label, SuggestedStartLocation = folder,
                SuggestedFileName = name + "." + extension,
                DefaultExtension = extension, ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType(label) { Patterns = ["*." + extension] }]
            });
            if (!Current()) return;
            if (file is null) { _bindings?.ShowNotice("Export cancelled."); return; }
            if (!Path.GetExtension(file.Name).Equals("." + extension, StringComparison.OrdinalIgnoreCase))
            {
                _bindings?.ShowNotice("Choose a filename ending in ." + extension + " for this export.");
                return;
            }
            var target = file.TryGetLocalPath() is { Length: > 0 } path ? WorkExportDestination.Capture(path) : null;
            _bindings?.ShowNotice("Preparing " + label + "…");
            var layouts = command.Format == CanvasExportFormat.Canvas ? Array.Empty<CanvasNativeViewport.BlockPixels>()
                : _viewport!.Blocks.CaptureForExport(_blocks);
            var bytes = await Task.Run(() => ExportDrawing(document, command.Format, layouts, token), token);
            if (!Current() || (await readiness.CheckAsync(token)).State != CakeOS.Cui.Runtime.CuiSceneAvailabilityState.Ready || !Current())
            {
                if (!_disposed) _bindings?.ShowNotice("The drawing changed. Export again to save the current version.");
                return;
            }
            if (target is not null)
            {
                await target.CommitAsync(bytes, token, Current, maximumBytes: 256 * 1024 * 1024);
            }
            else
            {
                // A document provider may own the destination without a local path.
                await using var stream = await file.OpenWriteAsync();
                if (!Current()) return;
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(bytes, token);
                await stream.FlushAsync(token);
            }
            if (!_disposed) _bindings?.ShowNotice($"Exported {file.Name}.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or NotSupportedException)
        {
            if (!_disposed) _bindings?.ShowNotice("Couldn’t export the drawing. " + error.Message);
        }
        finally
        {
            _exporting = false;
            if (!_disposed) _bindings?.RefreshAvailability();
        }
    }

    private static byte[] ExportDrawing(CanvasRnoteDocument document, CanvasExportFormat format,
        IReadOnlyList<CanvasNativeViewport.BlockPixels> layouts, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (format == CanvasExportFormat.Canvas)
        {
            var copy = document.Snapshot;
            copy.SemanticHistory = null;
            copy.CollaborationMetadata = new CanvasCollaborationMetadata();
            return CanvasArtifactCodec.Serialize(copy);
        }
        var native = document.ExportRnote();
        if (format == CanvasExportFormat.Rnote && layouts.Count == 0) return native;
        using var drawing = RnoteCanvasEngine.Open(native);
        foreach (var layer in layouts)
        {
            token.ThrowIfCancellationRequested();
            var rect = layer.Bounds;
            drawing.AddExportBlock(layer.Png, rect.X, rect.Y, rect.Width, rect.Height);
        }
        if (format == CanvasExportFormat.Rnote) return drawing.Save();
        token.ThrowIfCancellationRequested();
        if (format == CanvasExportFormat.Pdf) return drawing.ExportPdf();
        if (format == CanvasExportFormat.Svg) return drawing.Render().Svg;
        var pixels = drawing.Paint(4096).Raster;
        token.ThrowIfCancellationRequested();
        return CakeOS.Cui.Runtime.CuiRasterAsset.EncodePng(pixels.PremultipliedBgra, pixels.Width, pixels.Height, pixels.Stride);
    }
}
