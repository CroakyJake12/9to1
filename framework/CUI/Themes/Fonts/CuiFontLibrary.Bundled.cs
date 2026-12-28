using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Platform;

namespace CakeOS.Cui.Themes.Fonts;

public static partial class CuiFontLibrary
{
    private static BundledCollection? _included;

    // Called under Gate, after Avalonia has supplied its actual font manager.
    // Shared across themes and profile changes. Only the small face index is read here.
    private static IReadOnlyList<CuiFontFamilyInfo> IncludedFamilies()
    {
        if (_included != null) return _included.Families;
        var uri = new Uri(BundledCollection.Root + "sources.json");
        if (!AssetLoader.Exists(uri)) return [];
        using var stream = AssetLoader.Open(uri);
        using var index = JsonDocument.Parse(stream);
        var collection = new BundledCollection(index.RootElement);
        FontManager.Current.AddFontCollection(collection);
        _included = collection;
        return collection.Families;
    }

    /// <summary>Weights offered by actual faces, separate from the family list.</summary>
    public static int[] AvailableWeights(string? name, bool italic = false)
    {
        if (!TryGetFamily(name, out var family) || family == null) return [];
        var style = italic ? FontStyle.Italic : FontStyle.Normal;
        var set = family.Typefaces.Where(x => x.Style == style).ToArray();
        if (set.Length == 0) set = family.Typefaces.ToArray();
        return set.Select(x => (int)x.Weight).Where(w => w is >= 1 and <= 1000).Distinct().Order().ToArray();
    }

    // Google supplies separate static faces. Several use the same legacy OS/2
    // weight (250 for both Thin and ExtraLight) or carry a historic subfamily
    // suffix. Select by the published family, weight and italic metadata.
    private sealed class BundledCollection : FontCollectionBase
    {
        internal const string Root = "avares://CakeOS.Cui.Runtime/Assets/Fonts/Google/";
        public override Uri Key { get; } = new("fonts:9to1-bundled");
        private readonly Dictionary<string, Face[]> _index = new(StringComparer.OrdinalIgnoreCase);
        internal IReadOnlyList<CuiFontFamilyInfo> Families { get; }
        private sealed record Face(CuiFontTypefaceInfo Info, Lazy<GlyphTypeface?> Glyph);

        internal BundledCollection(JsonElement manifest)
        {
            var families = new List<CuiFontFamilyInfo>();
            foreach (var item in manifest.GetProperty("families").EnumerateArray())
            {
                var name = item.GetProperty("name").GetString()!;
                var folder = item.GetProperty("directory").GetString()!;
                var faces = new List<Face>();
                foreach (var file in item.GetProperty("faces").EnumerateObject())
                {
                    var basename = Path.GetFileNameWithoutExtension(file.Name);
                    var style = basename.EndsWith('i') ? FontStyle.Italic : FontStyle.Normal;
                    var weight = int.Parse(basename.TrimEnd('i'), CultureInfo.InvariantCulture);
                    var info = new CuiFontTypefaceInfo(style, (FontWeight)weight, FontStretch.Normal);
                    var url = new Uri(Root + folder + "/" + file.Name);
                    faces.Add(new(info, new Lazy<GlyphTypeface?>(() => Load(name, info, url))));
                }
                _index.Add(name, faces.OrderBy(f => (int)f.Info.Weight).ToArray());
                var family = new FontFamily($"{Key.AbsoluteUri}#{name}, {BundledInterfaceFamily}");
                families.Add(new(name, CuiFontOrigin.BuiltIn, false, family,
                    DistinctFaces(faces.Select(x => x.Info)), []));
            }
            Families = families.AsReadOnly();
        }

        private GlyphTypeface? Load(string family, CuiFontTypefaceInfo face, Uri uri)
        {
            using var stream = AssetLoader.Open(uri);
            TryAddGlyphTypeface(stream, out var glyph);
            if (glyph == null) return null;
            TryAddGlyphTypeface(family, new FontCollectionKey(face.Style, face.Weight, face.Stretch), glyph);
            return glyph;
        }

        public override bool TryGetGlyphTypeface(string familyName, FontStyle style, FontWeight weight,
            FontStretch stretch, [NotNullWhen(true)] out GlyphTypeface? glyphTypeface)
        {
            glyphTypeface = null;
            if (!_index.TryGetValue(familyName, out var faces)) return false;
            var preferred = style == FontStyle.Normal ? FontStyle.Normal : FontStyle.Italic;
            Face? best = null;
            var distance = int.MaxValue;
            foreach (var face in faces)
            {
                var delta = Math.Abs((int)weight - (int)face.Info.Weight) + (face.Info.Style == preferred ? 0 : 2000);
                if (delta < distance) { distance = delta; best = face; }
            }
            glyphTypeface = best?.Glyph.Value;
            return glyphTypeface != null;
        }
    }
}
