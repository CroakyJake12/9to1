#if !ANDROID
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Haven.Application;
using Haven.Core;
using SkiaSharp;

namespace Haven.Desktop.Views.Pages.Imagine;

/// <summary>Flat OpenRaster stacks. Archive names are lookup keys only. Native Frame
/// projects keep editable text and masks when a raster layer copy is written.</summary>
internal static class FrameOpenRaster
{
    private const int MaxLayers = 16;
    private const int MaxBytes = 128 * 1024 * 1024;
    private const int MaxImageBytes = 16 * 1024 * 1024 - 1;
    private const long MaxPixels = 32L * 1024 * 1024;
    private static readonly string[] Blends =
        ["svg:src-over", "svg:multiply", "svg:screen", "svg:overlay", "svg:darken", "svg:lighten"];

    internal sealed record Layer(string Name, byte[] Png, ImagineTransform Bounds,
        FrameLayerProperties Properties, bool Visible, bool Locked);
    internal sealed record Composition(int Width, int Height, List<Layer> Layers);

    private static void CheckCanvas(int width, int height, int count)
    {
        if (count is < 1 or > MaxLayers || width is < 1 or > 8192 || height is < 1 or > 8192 ||
            (long)width * height > 16_777_216 || (long)width * height * count > MaxPixels)
            throw new InvalidDataException("Use 1–16 layers, up to 16 megapixels per image and 32 across the stack.");
    }

    private static byte[] Read(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length < 1 || entry.Length > limit)
            throw new InvalidDataException("An OpenRaster entry exceeds the supported size.");
        var buffer = new byte[(int)entry.Length];
        using var source = entry.Open();
        source.ReadExactly(buffer);
        if (source.ReadByte() != -1) throw new InvalidDataException("An archive entry has an inconsistent length.");
        return buffer;
    }

    // Check the standard, single-volume ZIP directory before allocating any entries.
    private static void CheckDirectory(Stream input)
    {
        if (input.Length is < 22 or > MaxBytes)
            throw new InvalidDataException("Choose an OpenRaster file up to 128 MiB.");
        Span<byte> end = stackalloc byte[22];
        input.Position = input.Length - end.Length;
        input.ReadExactly(end);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054b50 ||
            BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != 0 ||
            count is < 3 or > 32 || BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) != count ||
            size > 65536 || (long)offset + size != input.Length - end.Length)
            throw new InvalidDataException("Use a single standard OpenRaster archive without a comment.");
        input.Position = 0;
    }

    internal static Composition Open(string path, CancellationToken token)
    {
        if (new FileInfo(path).LinkTarget is not null) throw new InvalidDataException("Choose the original OpenRaster file.");
        using var stream = File.OpenRead(path);
        CheckDirectory(stream);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName;
            if (name.Length is < 1 or > 256 || name.Contains('\\') || name.Contains(':') ||
                name.StartsWith('/') || name.Any(char.IsControl) || name.Split('/').Any(x => x is "." or "..") ||
                !names.Add(name) || names.Count > 32 || entry.Length is < 0 or > MaxImageBytes ||
                (total += entry.Length) > MaxBytes)
                throw new InvalidDataException("The archive contains an invalid name, duplicate or oversized entry.");
        }
        ZipArchiveEntry Get(string name) => archive.GetEntry(name) ??
            throw new InvalidDataException("A required layer or document entry is missing.");
        if (!Read(Get("mimetype"), 64).AsSpan().SequenceEqual("image/openraster"u8))
            throw new InvalidDataException("This file does not identify an OpenRaster image.");
        using var xml = new MemoryStream(Read(Get("stack.xml"), 65536), false);
        using var reader = XmlReader.Create(xml, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536
        });
        var document = XDocument.Load(reader);
        var root = document.Root;
        if (root is null || root.Name != "image" || root.Elements().ToArray() is not [{ } stack] ||
            stack.Name != "stack" || stack.Elements().Any(e => e.Name != "layer" || e.HasElements) ||
            (string?)stack.Attribute("opacity") is not (null or "1" or "1.0") ||
            (string?)stack.Attribute("composite-op") is not (null or "svg:src-over") ||
            (string?)stack.Attribute("visibility") is not (null or "visible"))
            throw new InvalidDataException("This file uses groups, effects or masks. Export a copy with a flat stack of PNG layers.");
        var width = (int?)root.Attribute("w") ?? 0;
        var height = (int?)root.Attribute("h") ?? 0;
        CheckCanvas(width, height, stack.Elements().Count());
        var layers = new List<Layer>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        long pixels = 0;
        foreach (var item in stack.Elements().Reverse())
        {
            token.ThrowIfCancellationRequested();
            var source = (string?)item.Attribute("src") ?? "";
            var name = ((string?)item.Attribute("name") ?? "").Trim();
            if (name.Length == 0) name = $"Layer {layers.Count + 1}";
            var blend = Array.IndexOf(Blends, (string?)item.Attribute("composite-op") ?? Blends[0]);
            var opacity = (double?)item.Attribute("opacity") ?? 1;
            var x = (int?)item.Attribute("x") ?? 0;
            var y = (int?)item.Attribute("y") ?? 0;
            var visible = (string?)item.Attribute("visibility") ?? "visible";
            var locked = (string?)item.Attribute("edit-locked") ?? "false";
            if (name.Length > 160 || blend < 0 || !double.IsFinite(opacity) || opacity is < 0 or > 1 ||
                x is < -16384 or > 16384 || y is < -16384 or > 16384 ||
                !source.StartsWith("data/", StringComparison.Ordinal) || !source.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                !used.Add(source) || visible is not ("visible" or "hidden") || locked is not ("true" or "false"))
                throw new InvalidDataException("Check the image, blend mode and properties on each layer.");
            var bytes = Read(Get(source), MaxImageBytes);
            using var data = new MemoryStream(bytes, false);
            using var codec = SKCodec.Create(data);
            if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
                codec.Info.Width is < 1 or > 8192 || codec.Info.Height is < 1 or > 8192 ||
                (long)codec.Info.Width * codec.Info.Height > 16_777_216 ||
                (pixels += (long)codec.Info.Width * codec.Info.Height) > MaxPixels)
                throw new InvalidDataException("The layer exceeds the supported image dimensions.");
            using var decoded = SKBitmap.Decode(bytes) ?? throw new InvalidDataException("A layer could not be decoded.");
            layers.Add(new(name, bytes, new(x, y, decoded.Width, decoded.Height),
                new((int)Math.Round(opacity * 100), (FrameBlend)blend), visible == "visible", locked == "true"));
        }
        return new(width, height, layers);
    }

    internal static void Write(Stream output, ImagineProject project, byte[] preview, CancellationToken token)
    {
        var width = checked((int)Math.Round(project.CanvasWidth));
        var height = checked((int)Math.Round(project.CanvasHeight));
        CheckCanvas(width, height, project.Objects.Length);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, true);
        void Add(string name, ReadOnlySpan<byte> data)
        {
            if (data.Length > MaxImageBytes || output.Position + data.Length > MaxBytes - 65536)
                throw new InvalidDataException("Use smaller images for this OpenRaster copy.");
            using var destination = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
            destination.Write(data);
        }
        Add("mimetype", "image/openraster"u8);
        var stack = new XElement("stack");
        var index = 0;
        foreach (var layer in project.Objects.OrderBy(item => item.ZIndex).Reverse())
        {
            token.ThrowIfCancellationRequested();
            var style = FrameLayerProperties.Read(layer);
            var name = $"data/layer{index++:D2}.png";
            Add(name, ImagineRasterExporter.LayerPng(project, layer, token));
            stack.Add(new XElement("layer", new XAttribute("name", layer.Name), new XAttribute("src", name),
                new XAttribute("opacity", (style.Opacity / 100d).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("visibility", layer.IsVisible ? "visible" : "hidden"),
                new XAttribute("edit-locked", layer.IsLocked ? "true" : "false"),
                new XAttribute("composite-op", Blends[(int)style.Blend]), new XAttribute("x", 0), new XAttribute("y", 0)));
        }
        var root = new XElement("image", new XAttribute("version", "0.0.3"), new XAttribute("name", project.Name),
            new XAttribute("w", width), new XAttribute("h", height), stack);
        Add("stack.xml", System.Text.Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting)));
        Add("mergedimage.png", preview);
        var scale = Math.Min(1, 256d / Math.Max(width, height));
        var size = new SKImageInfo(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
        using var bitmap = SKBitmap.Decode(preview) ?? throw new InvalidDataException("The preview could not be decoded.");
        using var thumb = SKSurface.Create(size) ?? throw new InvalidDataException("The thumbnail could not be rendered.");
        thumb.Canvas.DrawBitmap(bitmap, new SKRect(0, 0, size.Width, size.Height));
        using var snapshot = thumb.Snapshot();
        using var png = snapshot.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidDataException("The thumbnail could not be encoded.");
        Add("Thumbnails/thumbnail.png", png.ToArray());
    }
}
#endif
