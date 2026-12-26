using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Media;

namespace CakeOS.Cui.Themes.Fonts;

public static partial class CuiFontLibrary
{
    private static readonly Uri ProbeCollectionKey = new("fonts:9to1-probe", UriKind.Absolute);

    /// <summary>
    /// Reads a host-supplied user file stream once with a hard 64 MiB bound, then
    /// validates its basename, sfnt tables and Avalonia glyph metadata.
    /// </summary>
    public static async Task<CuiValidatedFont> ReadLocalFontAsync(
        Stream source, string basename, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        _ = ValidateFontBasename(basename);
        if (!source.CanRead)
        {
            throw new CuiFontLibraryException("FONT_STREAM_UNREADABLE",
                "The selected font file stream is not readable.");
        }

        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var memory = new MemoryStream();
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0) break;
                if (memory.Length + read > MaximumFontBytes)
                {
                    throw new CuiFontLibraryException("FONT_TOO_LARGE",
                        $"Choose a TTF or OTF font file of at most {MaximumFontBytes / (1024 * 1024)} MiB.");
                }
                memory.Write(buffer, 0, read);
            }

            if (memory.Length == 0)
                throw new CuiFontLibraryException("FONT_EMPTY", "The selected font file is empty.");
            return ValidateLocalFont(memory.ToArray(), basename);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>Validates a bounded in-memory TTF/OTF file and extracts actual Avalonia metadata.</summary>
    public static CuiValidatedFont ValidateLocalFont(ReadOnlyMemory<byte> content, string basename)
    {
        _ = ValidateFontBasename(basename);
        if (content.IsEmpty)
            throw new CuiFontLibraryException("FONT_EMPTY", "The selected font file is empty.");
        if (content.Length > MaximumFontBytes)
        {
            throw new CuiFontLibraryException("FONT_TOO_LARGE",
                $"Choose a TTF or OTF font file of at most {MaximumFontBytes / (1024 * 1024)} MiB.");
        }

        var parsed = ParseFontBytes(content, basename);
        return new CuiValidatedFont(
            basename, parsed.Extension, parsed.Sha256, content.Length, parsed.FamilyName,
            parsed.Aliases, parsed.Style, parsed.Weight, parsed.Stretch, content);
    }

    private static ParsedFont ParseFontBytes(ReadOnlyMemory<byte> content, string basename)
    {
        var extension = ValidateFontBasename(basename);
        ValidateSfnt(content.Span, basename);

        CuiLocalFontCollection probe;
        try
        {
            probe = new CuiLocalFontCollection(ProbeCollectionKey);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new CuiFontLibraryException("FONT_ENGINE_UNAVAILABLE",
                "Avalonia's font engine is not initialized yet. Activate fonts after application font setup.", ex);
        }

        using (probe)
        {
            using var stream = CreateContentStream(content);
            GlyphTypeface? glyph;
            try
            {
                if (!probe.TryAddGlyphTypeface(stream, out glyph) || glyph is null)
                {
                    throw new CuiFontLibraryException("FONT_INVALID",
                        $"The font '{basename}' is not a readable TrueType or OpenType font.");
                }
            }
            catch (CuiFontLibraryException)
            {
                throw;
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException
                or NotSupportedException or IOException)
            {
                throw new CuiFontLibraryException("FONT_INVALID",
                    $"The font '{basename}' is corrupt or not a readable TrueType or OpenType font.", ex);
            }

            if (glyph.GlyphCount <= 0 ||
                !Enum.IsDefined(glyph.Style) ||
                !Enum.IsDefined(glyph.Stretch) ||
                (int)glyph.Weight is <= 0 or > 1000)
            {
                throw new CuiFontLibraryException("FONT_INVALID",
                    $"The font '{basename}' has invalid glyph or style metadata.");
            }

            var canonical = NormalizeFamilyName(glyph.TypographicFamilyName)
                            ?? NormalizeFamilyName(glyph.FamilyName);
            if (canonical is null)
            {
                throw new CuiFontLibraryException("FONT_INVALID",
                    $"The font '{basename}' does not declare a safe canonical family name.");
            }

            var aliases = new List<string>();
            AddAlias(glyph.TypographicFamilyName);
            AddAlias(glyph.FamilyName);
            foreach (var alias in glyph.FamilyNames.Values) AddAlias(alias);

            var sha = Convert.ToHexStringLower(SHA256.HashData(content.Span));
            return new ParsedFont(
                basename, extension, sha, content.Length, canonical, aliases,
                glyph.Style, glyph.Weight, glyph.Stretch);

            void AddAlias(string? value)
            {
                if (aliases.Count >= 32) return;
                var normalized = NormalizeFamilyName(value);
                if (normalized is null || normalized.Equals(canonical, StringComparison.OrdinalIgnoreCase)) return;
                if (!aliases.Contains(normalized, StringComparer.OrdinalIgnoreCase)) aliases.Add(normalized);
            }
        }
    }

    private static string ValidateFontBasename(string? basename)
    {
        if (string.IsNullOrEmpty(basename) || basename.Length > 255 ||
            basename is "." or ".." || basename.IndexOfAny(['/', '\\', ':']) >= 0 ||
            Path.IsPathRooted(basename) || basename.Any(char.IsControl))
        {
            throw new CuiFontLibraryException("FONT_BASENAME_INVALID",
                "Choose a font file with a valid name.");
        }

        var extension = Path.GetExtension(basename);
        if (!extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".otf", StringComparison.OrdinalIgnoreCase))
        {
            throw new CuiFontLibraryException("FONT_EXTENSION_UNSUPPORTED",
                "Choose a single-face TrueType (.ttf) or OpenType (.otf) font file.");
        }
        return extension[1..].ToLowerInvariant();
    }

    private static void ValidateSfnt(ReadOnlySpan<byte> bytes, string basename)
    {
        if (bytes.Length < 12)
            throw new CuiFontLibraryException("FONT_INVALID", $"The font '{basename}' is truncated.");
        var signature = ReadUInt32(bytes[..4]);
        if (signature == 0x74746366)
        {
            throw new CuiFontLibraryException("FONT_COLLECTION_UNSUPPORTED",
                "Choose a single-face TTF or OTF file. Collections are unsupported.");
        }
        if (signature is not (0x00010000 or 0x4F54544F or 0x74727565))
        {
            throw new CuiFontLibraryException("FONT_INVALID",
                $"The font '{basename}' does not have a TrueType or OpenType sfnt signature.");
        }

        var tableCount = ReadUInt16(bytes[4..6]);
        if (tableCount is < 1 or > 512)
            throw new CuiFontLibraryException("FONT_INVALID", $"The font '{basename}' has an invalid table count.");
        var directoryEnd = 12L + (tableCount * 16L);
        if (directoryEnd > bytes.Length)
            throw new CuiFontLibraryException("FONT_INVALID", $"The font '{basename}' has a truncated table directory.");

        var tables = new Dictionary<string, (uint Offset, uint Length)>(StringComparer.Ordinal);
        for (var index = 0; index < tableCount; index++)
        {
            var record = bytes.Slice(12 + (index * 16), 16);
            for (var character = 0; character < 4; character++)
            {
                if (record[character] is < 0x20 or > 0x7E)
                    throw new CuiFontLibraryException("FONT_INVALID", $"The font '{basename}' has an invalid table tag.");
            }

            var tag = Encoding.ASCII.GetString(record[..4]);
            if (!tables.TryAdd(tag, (ReadUInt32(record[8..]), ReadUInt32(record[12..]))))
                throw new CuiFontLibraryException("FONT_INVALID", $"The font '{basename}' repeats a table tag.");

            var (offset, length) = tables[tag];
            if (length == 0)
            {
                if (offset > bytes.Length)
                    throw new CuiFontLibraryException("FONT_INVALID", $"The font '{basename}' has an out-of-bounds empty table.");
                continue;
            }
            if (offset < directoryEnd || offset > bytes.Length || length > bytes.Length - offset)
                throw new CuiFontLibraryException("FONT_INVALID", $"The font '{basename}' has an out-of-bounds table.");
        }

        RequireTable("cmap", 4);
        RequireTable("head", 54);
        RequireTable("maxp", 6);
        RequireTable("name", 6);
        var hasTrueTypeOutlines = tables.ContainsKey("glyf") && tables.ContainsKey("loca");
        var hasOpenTypeOutlines = tables.ContainsKey("CFF ") || tables.ContainsKey("CFF2");
        if (!hasTrueTypeOutlines && !hasOpenTypeOutlines)
            throw new CuiFontLibraryException("FONT_INVALID", $"The font '{basename}' has no outline table.");

        void RequireTable(string tag, uint minimumLength)
        {
            if (!tables.TryGetValue(tag, out var table) || table.Length < minimumLength)
                throw new CuiFontLibraryException("FONT_INVALID", $"The font '{basename}' is missing a valid '{tag}' table.");
        }
    }

    private static string? NormalizeFamilyName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > 128 ||
            trimmed.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
            trimmed.IndexOfAny([',', '#']) >= 0 ||
            trimmed.Any(char.IsControl))
        {
            return null;
        }
        return trimmed;
    }

    internal static MemoryStream CreateContentStream(ReadOnlyMemory<byte> content)
    {
        if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(content, out var segment) &&
            segment.Array is not null)
        {
            return new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false);
        }
        return new MemoryStream(content.ToArray(), writable: false);
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> value) =>
        (ushort)((value[0] << 8) | value[1]);

    private static uint ReadUInt32(ReadOnlySpan<byte> value) =>
        ((uint)value[0] << 24) | ((uint)value[1] << 16) | ((uint)value[2] << 8) | value[3];

    private sealed record ParsedFont(
        string Basename,
        string Extension,
        string Sha256,
        long SizeBytes,
        string FamilyName,
        IReadOnlyList<string> Aliases,
        FontStyle Style,
        FontWeight Weight,
        FontStretch Stretch);
}
