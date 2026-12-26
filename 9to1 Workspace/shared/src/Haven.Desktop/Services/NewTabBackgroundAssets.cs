using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using SkiaSharp;

namespace Haven.Desktop.Services;

internal sealed class NewTabBackgroundImageCandidate(byte[] encoded, Bitmap bitmap) : IDisposable
{
    internal ReadOnlyMemory<byte> Encoded { get; } = encoded;
    internal Bitmap Bitmap { get; } = bitmap;
    public void Dispose() => Bitmap.Dispose();
}

/// <summary>Imports a user-picked background into this profile. Preferences keep only its content digest.</summary>
internal sealed class NewTabBackgroundAssets(string dataDirectory, string profileId)
    : ProfileImageAssets(dataDirectory, profileId, ProfileImagePurpose.Background);

internal enum ProfileImagePurpose { Background, Portrait }

/// <summary>One local picker and bounded decoder. Callers supply the current
/// profile. Background images and cropped portraits never share a namespace.</summary>
internal class ProfileImageAssets
{
    private readonly bool _portrait;
    private const int MaxFileBytes = 20 * 1024 * 1024;
    private const long MaxPixels = 32_000_000;
    private readonly string _directory;

    internal ProfileImageAssets(string dataDirectory, string profileId, ProfileImagePurpose purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        var profileKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profileId)));
        _portrait = purpose == ProfileImagePurpose.Portrait;
        _directory = Path.Combine(dataDirectory, _portrait ? "assistant-portraits" : "new-tab-backgrounds", profileKey);
    }

    internal async Task<NewTabBackgroundImageCandidate?> PickAsync(TopLevel owner, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!owner.StorageProvider.CanOpen)
            throw new InvalidOperationException("A local image picker is unavailable in this window.");
        var selection = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _portrait ? "Choose an assistant picture" : "Choose a New Tab background",
            FileTypeFilter = [new("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"] }]
        });
        using var file = selection.FirstOrDefault();
        token.ThrowIfCancellationRequested();
        if (file is null) return null;
        await using var stream = await file.OpenReadAsync();
        var selected = await ReadCandidateAsync(stream, token);
        if (!_portrait) return selected;
        using (selected)
        using (var encoded = new MemoryStream())
        {
            AvatarStore.WritePortrait(selected.Bitmap, encoded);
            encoded.Position = 0;
            return await ReadCandidateAsync(encoded, token);
        }
    }

    internal async Task<NewTabBackgroundImageCandidate> ReadCandidateAsync(Stream source, CancellationToken token)
    {
        var bytes = await ReadImageBytesAsync(source, token).ConfigureAwait(false);
        var bitmap = await Task.Run(() => Decode(bytes), token).ConfigureAwait(false);
        return new(bytes, bitmap);
    }

    internal async Task<string> AdoptAsync(NewTabBackgroundImageCandidate candidate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var id = Convert.ToHexStringLower(SHA256.HashData(candidate.Encoded.Span));
        if (_portrait && !OperatingSystem.IsWindows())
            Directory.CreateDirectory(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else Directory.CreateDirectory(_directory);
        if (new DirectoryInfo(_directory).LinkTarget is not null)
            throw new IOException("Choose an image in the original profile.");
        var temporary = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
                Share = FileShare.None, Options = FileOptions.Asynchronous, BufferSize = 81920 };
            if (_portrait && !OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var output = new FileStream(temporary, options))
                await output.WriteAsync(candidate.Encoded, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Concurrent imports of the same digest have identical content. A re-import can also repair a lost asset.
            File.Move(temporary, Path.Combine(_directory, id), overwrite: true);
            return id;
        }
        finally { File.Delete(temporary); }
    }

    internal async Task<Bitmap?> LoadAsync(string id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("The saved image reference is invalid.");
        byte[] bytes;
        try
        {
            var path = Path.Combine(_directory, id.ToLowerInvariant());
            if (new DirectoryInfo(_directory).LinkTarget is not null || new FileInfo(path).LinkTarget is not null) return null;
            await using var source = new FileStream(path, FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, FileOptions.Asynchronous);
            bytes = await ReadImageBytesAsync(source, token).ConfigureAwait(false);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        if (!Convert.ToHexStringLower(SHA256.HashData(bytes)).Equals(id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The stored image has changed. Choose it again.");
        return await Task.Run(() => Decode(bytes, _portrait), token).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadImageBytesAsync(Stream source, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > MaxFileBytes)
                throw new InvalidDataException("Choose an image smaller than 20 MiB.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    private static Bitmap Decode(byte[] bytes, bool portrait = false)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            throw new InvalidDataException("Choose a PNG, JPEG or WebP image.");
        var info = codec.Info;
        if (portrait && (info.Width != 256 || info.Height != 256)) throw new InvalidDataException("Invalid portrait size.");
        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > MaxPixels)
            throw new InvalidDataException("Choose an image up to 32 megapixels.");
        using var pixels = new SKBitmap(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("The image could not be decoded completely.");
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels.GetPixels(),
            new PixelSize(info.Width, info.Height), new Vector(96, 96), pixels.RowBytes);
    }
}
