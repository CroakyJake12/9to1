#if !ANDROID
using System.Security.Cryptography;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Haven.Desktop.Services;
using HavenOS.Apps.Assistants.NativeUI;

namespace Haven.Desktop.Views.Pages.Assistants;

internal sealed partial class NativeAssistantsDesktopPage
{
    private AssistantPortraits? _portraits;

    // The view only sees a cropped bitmap. File handles remain in the native
    // picker. Never infer a file name or a permission from a definition.
    private sealed class AssistantPortraits(NativeAssistantsDesktopPage owner, string directory)
        : IAssistantPortraitSource, IDisposable
    {
        private readonly ProfileImageAssets _assets = new(directory, owner._den.Actor.ProfileId, ProfileImagePurpose.Portrait);
        private readonly Dictionary<string, Bitmap> _images = new(StringComparer.Ordinal);
        private NewTabBackgroundImageCandidate? _pending;
        private string? _pendingKey;

        public IImage? Resolve(string key) => key == _pendingKey ? _pending?.Bitmap : _images.GetValueOrDefault(key);
        private static bool IsPhoto(string key) => key.Length == 70 && key.StartsWith("photo-", StringComparison.Ordinal) &&
            key[6..].All(char.IsAsciiHexDigit);

        private async Task CheckActorAsync(CancellationToken token)
        {
            owner.DemandAlive();
            if (await owner.ReadActualActorAsync(token) != owner._den.Actor)
                throw new UnauthorizedAccessException("The profile changed while choosing the avatar.");
            token.ThrowIfCancellationRequested();
            owner.DemandAlive();
        }

        public async Task PrepareAsync(IReadOnlyList<string> ids, CancellationToken token)
        {
            foreach (var key in ids.Where(IsPhoto))
            {
                if (_images.ContainsKey(key)) continue;
                token.ThrowIfCancellationRequested();
                try
                {
                    if (await _assets.LoadAsync(key[6..], token) is { } bitmap) _images.Add(key, bitmap);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    // Keep the reference so a missing or corrupt asset can be replaced by the user.
                    System.Diagnostics.Trace.TraceWarning("Assistant picture could not be read ({0}).", error.GetType().Name);
                }
            }
        }

        public async Task<string?> PickAsync(CancellationToken token)
        {
            await CheckActorAsync(token);
            var image = await _assets.PickAsync(owner._originalWindow, token);
            if (image is null) return null;
            try { await CheckActorAsync(token); }
            catch { image.Dispose(); throw; }
            _pending?.Dispose();
            _pending = image;
            return _pendingKey = "photo-" + Convert.ToHexStringLower(SHA256.HashData(image.Encoded.Span));
        }

        public async Task PersistAsync(string key, CancellationToken token)
        {
            if (_pending is not { } image || _pendingKey != key) return;
            await CheckActorAsync(token);
            var id = await _assets.AdoptAsync(image, token);
            await CheckActorAsync(token);
            if (!ReferenceEquals(_pending, image) || "photo-" + id != key)
                throw new InvalidDataException("The selected picture changed. Choose the picture again.");
            if (!_images.TryAdd(key, image.Bitmap)) image.Dispose();
            _pending = null;
            _pendingKey = null;
        }

        public void Dispose()
        {
            _pending?.Dispose();
            foreach (var bitmap in _images.Values) bitmap.Dispose();
            _images.Clear();
        }
    }
}
#endif
