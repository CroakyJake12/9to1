using Avalonia.Media;
using Avalonia.Media.Imaging;
using Haven.Core;
using Haven.Desktop.HavenUI.Backend;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>Page-owned, read-only cache. A draw command cannot initiate an
/// attachment read or choose a path. Only the active document's store can.</summary>
internal sealed class WriteAttachmentImages : IHavenAvaloniaImageResolver, IDisposable
{
    private const string Prefix = "write-attachment://";
    private readonly HavenAvaloniaImageResolver _assets = new();
    private readonly Dictionary<string, Bitmap> _images = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loading = new(StringComparer.Ordinal);
    private NotesDocument? _owner;
    private long _pixels;
    public const int Limit = CuiRasterAsset.MaxBytes;

    public static string Key(NotesMediaData media) => $"{Prefix}{media.AttachmentId:N}/{media.Sha256}";

    public bool TryResolve(string source, out IImage? image)
    {
        if (!source.StartsWith(Prefix, StringComparison.Ordinal)) return _assets.TryResolve(source, out image);
        image = _images.GetValueOrDefault(source);
        return image is not null;
    }

    public void SetOwner(NotesDocument? owner)
    {
        if (ReferenceEquals(owner, _owner)) return;
        foreach (var image in _images.Values) image.Dispose();
        _images.Clear();
        _loading.Clear();
        _owner = owner;
        _pixels = 0;
    }

    public bool Begin(NotesDocument owner, string key) =>
        ReferenceEquals(_owner, owner) && !_images.ContainsKey(key) && _loading.Add(key);

    public void Finish(NotesDocument owner, string key, byte[]? bytes)
    {
        if (!ReferenceEquals(_owner, owner)) return;
        _loading.Remove(key);
        if (bytes is null || _images.ContainsKey(key)) return;
        var (width, height) = Measure(bytes);
        var pixels = (long)width * height;
        if (_pixels + pixels > 48_000_000) throw new InvalidDataException("Image preview memory limit reached.");
        using var input = new MemoryStream(bytes, writable: false);
        _images[key] = new Bitmap(input);
        _pixels += pixels;
    }

    public static (int Width, int Height) Measure(byte[] bytes)
    {
        var (width, height, _) = CuiRasterAsset.Inspect(bytes);
        return (width, height);
    }

    public static Task<byte[]> ReadAsync(string path, long expectedLength, string expectedHash) =>
        CuiRasterAsset.ReadAsync(path, expectedLength, expectedHash);

    public void Dispose() => SetOwner(null);
}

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
