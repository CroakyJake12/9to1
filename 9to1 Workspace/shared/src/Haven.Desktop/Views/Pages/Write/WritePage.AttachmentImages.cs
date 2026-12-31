using Haven.Core;

namespace Haven.Desktop.Views.Pages.Write;

public sealed partial class WritePage
{
    private readonly WriteAttachmentImages _images = new();

    private void PresentDocument(NotesDocument document, int index, int count)
    {
        _images.SetOwner(document);
        _route.SetDocument(document, index, count);
        foreach (var block in document.Sections.SelectMany(s => s.Pages).SelectMany(p => p.Blocks))
            if (block.Kind == NotesBlockKind.Image && block.Media is { } media) QueuePicture(document, media);
    }

    private void QueuePicture(NotesDocument document, NotesMediaData media)
    {
        if (_wordAttachments is not { } store || media.AttachmentId == Guid.Empty || media.Sha256 is not { Length: 64 }) return;
        var key = WriteAttachmentImages.Key(media);
        if (!_images.Begin(document, key)) return;
        var (id, length, hash) = (media.AttachmentId, media.SizeBytes, media.Sha256);
        RunOriginalEvent(async () =>
        {
            try
            {
                var path = await ObserveOriginalAsync(() => store.ResolvePathAsync(id, CancellationToken.None));
                if (!CanPublishOriginal || !ReferenceEquals(_route.Document, document)) return;
                var bytes = await ObserveOriginalAsync(() => WriteAttachmentImages.ReadAsync(path, length, hash));
                Publish(() =>
                {
                    if (!ReferenceEquals(_route.Document, document)) return;
                    _images.Finish(document, key, bytes);
                    Scene.InvalidateVisual();
                });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
            {
                Publish(() =>
                {
                    _images.Finish(document, key, null);
                    if (ReferenceEquals(_route.Document, document))
                        _route.SetStatus("Picture unavailable. The original attachment reference is unchanged.");
                });
            }
        });
    }
}
