using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace CakeOS.Cui.Themes.Fonts;

/// <summary>Avalonia font collection containing only validated local face streams.</summary>
internal sealed class CuiLocalFontCollection : FontCollectionBase
{
    private readonly Uri _key;

    internal CuiLocalFontCollection(Uri key)
    {
        _key = key ?? throw new ArgumentNullException(nameof(key));
    }

    public override Uri Key => _key;

    internal bool TryLoad(ReadOnlyMemory<byte> content, out GlyphTypeface? glyphTypeface)
    {
        using var stream = CuiFontLibrary.CreateContentStream(content);
        return TryAddGlyphTypeface(stream, out glyphTypeface);
    }
}
