using Avalonia;
using Avalonia.Threading;
using Haven.Application;

namespace HavenOS.Apps.Canvas;

public sealed partial class CanvasHostSurface
{
    /// <summary>Locates the visible editor tool strip for the one shared Work assistant.
    /// A null top while the editor is active means arrangement is not ready yet.
    /// No document content or capability is exposed by this presentation observation.</summary>
    public (bool EditorActive, double? Top) ObserveWorkChatToolbar(Visual relativeTo)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!EditorViewActive() || _view is not CanvasNativeCuiSurface editor) return (false, null);
        return (true, editor.ObserveFloatingToolsTop(relativeTo));
    }

    // A selection is only an identity. Inspect the saved revision using the
    // same Files read and semantic context owner again at send time.
    public sealed record SavedContext(DocumentLocation File, Guid Revision, Guid FilesRevision,
        Guid Page, Guid? Stroke, string Tool);

    public SavedContext? ObserveSavedContext()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!IsAlive || _busy || _preparing || _preparedClose is not null || _pendingRequest is not null ||
            _pendingAudit is not null || _pendingBeginAudit is not null || _requestUncertain ||
            _embeddedChooser || _embeddedTarget is not null || CurrentDocument is not { } location ||
            _view is not CanvasNativeCuiSurface editor || !HasRetainedCanvas() ||
            !ReferenceEquals(_content.Content, editor) || _opened is not { } opened || opened.Artifact.Pages.Count == 0)
            return null;
        return new(location, opened.Artifact.RevisionId, opened.CasRevisionId.Value,
            opened.Artifact.Pages[0].PageId, editor.SelectedStroke, editor.CurrentTool);
    }

    public Task<string?> ReadSavedSummaryAsync(SavedContext expected, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (expected != ObserveSavedContext() || _workspace is not { } original || _files is not { } files ||
            _openedFile is not { } file) return Task.FromResult<string?>(null);
        return _originalWork.RunOriginalAsync<string?>(async caller =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(caller, token, _lifetime.Token);
            var ct = lifetime.Token;
            async Task<CanvasAiTarget?> ReadOnUiAsync(CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                if (ObserveSavedContext() != expected) return null;
                await RequireOriginalOwnerAsync(original, expected.File.StoreId, cancellation);
                var latest = await Original(() => files.OpenAsync(file, expected.File.StoreId, cancellation));
                if (latest.CasRevisionId.Value != expected.FilesRevision || latest.Artifact.RevisionId != expected.Revision ||
                    latest.Artifact.ArtifactId != _opened?.Artifact.ArtifactId || ObserveSavedContext() != expected) return null;
                return new CanvasAiTarget(latest.Artifact, expected.File.FileId, expected.FilesRevision,
                    expected.Page, expected.Stroke.HasValue ? [expected.Stroke.Value] : [], expected.Tool, false);
            }
            async ValueTask<CanvasAiTarget?> ReadAsync(CancellationToken cancellation)
            {
                var dispatch = Dispatcher.UIThread.InvokeAsync<Task<CanvasAiTarget?>>(() => ReadOnUiAsync(cancellation),
                    DispatcherPriority.Normal, cancellation).GetTask();
                return await (await dispatch.ConfigureAwait(false)).ConfigureAwait(false);
            }
            try
            {
                var context = new CanvasAppAiContext(ReadAsync, Get<ResourceAuthorizationService>());
                var snapshot = await context.CaptureAsync(ct);
                if (expected != ObserveSavedContext()) return null;
                // Send the displayed summary only, never a donor blob, screenshot,
                // geometry dump, linked-owner content or unsaved local strokes.
                return snapshot.Summary + (expected.Stroke.HasValue ? " One saved stroke is selected." : "") +
                    " This summary does not include a picture or the contents of the drawing.";
            }
            catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException or IOException)
            {
                return null;
            }
        }, token);
    }
}
