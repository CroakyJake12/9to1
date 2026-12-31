using System.Security.Cryptography;
using SkiaSharp;

namespace CakeOS.Cui.Runtime;

/// <summary>Bounded raster input for document editors. The owning picker or attachment
/// store supplies the path. A document, clipboard item or draw command cannot choose it.</summary>
public static class CuiRasterAsset
{
    public const int MaxBytes = 24 * 1024 * 1024;
    public const int MaxPixels = 24_000_000;

    public static async Task<byte[]> ReadAsync(string path, long? expectedLength = null, string? expectedHash = null,
        CancellationToken cancellationToken = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = file.Length;
        if (expectedLength is not null && expectedLength != length)
            throw new InvalidDataException("The picture changed since it was added.");
        if (length is <= 0 or > MaxBytes)
            throw new InvalidDataException("Choose an image of up to 24 MB.");
        var bytes = new byte[(int)length];
        await file.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        if (file.Length != length || expectedHash is not null &&
            !Convert.ToHexString(SHA256.HashData(bytes)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The picture changed since it was added.");
        return bytes;
    }

    /// <summary>Encode an owned premultiplied BGRA drawing without any UI-thread controls.</summary>
    public static byte[] EncodePng(byte[] bgra, int width, int height, int stride)
    {
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384 || (long)width * height > MaxPixels ||
            stride < width * 4 || (long)stride * height != bgra.LongLength)
            throw new InvalidDataException("Invalid drawing pixel dimensions.");
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var data = bitmap.GetPixels();
        if (data == IntPtr.Zero) throw new InvalidOperationException("Unable to prepare drawing pixels.");
        for (var y = 0; y < height; y++)
            System.Runtime.InteropServices.Marshal.Copy(bgra, y * stride, IntPtr.Add(data, y * bitmap.RowBytes), width * 4);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        if (encoded is null || encoded.Size == 0) throw new InvalidDataException("Unable to encode the PNG image.");
        return encoded.ToArray();
    }

    /// <summary>Check the decoded size before allocating pixels. Editors admitting a
    /// new file can request a full decode to reject a truncated or damaged stream.</summary>
    public static (int Width, int Height, string? MediaType) Inspect(byte[] bytes, bool decode = false)
    {
        if (bytes.Length is 0 or > MaxBytes)
            throw new InvalidDataException("Choose an image of up to 24 MB.");
        using var input = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(input);
        if (codec is null) throw new InvalidDataException("Couldn’t read this picture.");
        var size = codec.Info;
        if (size.Width is <= 0 or > 16384 || size.Height is <= 0 or > 16384 ||
            (long)size.Width * size.Height > MaxPixels)
            throw new InvalidDataException("Choose an image of up to 24 megapixels.");
        if (decode)
        {
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
                throw new InvalidDataException("This picture is incomplete or damaged.");
        }
        var type = codec.EncodedFormat switch
        {
            SKEncodedImageFormat.Png => "image/png",
            SKEncodedImageFormat.Jpeg => "image/jpeg",
            SKEncodedImageFormat.Gif => "image/gif",
            SKEncodedImageFormat.Bmp => "image/bmp",
            SKEncodedImageFormat.Webp => "image/webp",
            _ => null
        };
        return (size.Width, size.Height, type);
    }
}
