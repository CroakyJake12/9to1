using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace CakeOS.Cui.Themes.Fonts;

/// <summary>Where a listed family comes from. No source contains a filesystem path.</summary>
public enum CuiFontOrigin
{
    BuiltIn,
    Installed,
    Local
}

/// <summary>One actual face exposed by an installed or 9to1-added family.</summary>
public sealed record CuiFontTypefaceInfo(FontStyle Style, FontWeight Weight, FontStretch Stretch);

/// <summary>Resolved family metadata for a picker or document/theme resolver.</summary>
public sealed record CuiFontFamilyInfo(
    string Name,
    CuiFontOrigin Origin,
    bool IsDefault,
    FontFamily FontFamily,
    IReadOnlyList<CuiFontTypefaceInfo> Typefaces,
    IReadOnlyList<string> Aliases);

/// <summary>Stable refusal from the font library; <see cref="Code"/> is suitable for host diagnostics.</summary>
public sealed class CuiFontLibraryException : IOException
{
    public CuiFontLibraryException(string code, string message) : base(message)
    {
        Code = code;
    }

    public CuiFontLibraryException(string code, string message, Exception innerException) : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>
/// A TTF/OTF file that passed sfnt, name and Avalonia parsing. The host store owns
/// persistence; the content is the bounded original bytes, never a document path.
/// </summary>
public sealed record CuiValidatedFont(
    string Basename,
    string Extension,
    string Sha256,
    long SizeBytes,
    string FamilyName,
    IReadOnlyList<string> Aliases,
    FontStyle Style,
    FontWeight Weight,
    FontStretch Stretch,
    ReadOnlyMemory<byte> Content);

/// <summary>
/// The single in-process registration for the current profile's 9to1-added fonts.
/// Disposing the current registration retires all its profile’s font keys.
/// </summary>
public sealed class CuiFontProfileRegistration : IDisposable
{
    internal IReadOnlyList<Uri> Keys { get; }
    internal IReadOnlyDictionary<string, GlyphTypeface> Faces { get; }
    private readonly Action<CuiFontProfileRegistration> _dispose;
    private int _disposed;

    internal CuiFontProfileRegistration(
        string profileId,
        IReadOnlyList<Uri> keys,
        IReadOnlyDictionary<string, GlyphTypeface> faces,
        IReadOnlyList<string> familyNames,
        Action<CuiFontProfileRegistration> dispose)
    {
        ProfileId = profileId;
        Keys = keys;
        Faces = faces;
        FamilyNames = familyNames;
        _dispose = dispose;
    }

    public string ProfileId { get; }

    /// <summary>Canonical local family names currently registered for this profile.</summary>
    public IReadOnlyList<string> FamilyNames { get; }

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    internal void MarkReplaced() => Interlocked.Exchange(ref _disposed, 1);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _dispose(this);
    }
}

/// <summary>
/// Product font discovery and in-process registration over Avalonia's actual font
/// manager. Installed families come from <see cref="FontManager.SystemFonts"/>; local
/// families are only those explicitly stored and attached by the host font library for
/// the current profile. This service adds no parallel registry and writes no files.
/// </summary>
public static partial class CuiFontLibrary
{
    public const string DefaultFamilyName = "Montserrat";
    public const int MaximumFontBytes = 64 * 1024 * 1024;
    public const int MaximumLocalFontFiles = 256;
    public const int MaximumFamilyNameLength = 256;

    public const string BundledInterfaceFamily =
        "avares://CakeOS.Cui.Runtime/Assets/Fonts/MontserratStatic#Montserrat";
    public const string BundledCodeFamily =
        "avares://CakeOS.Cui.Runtime/Assets/Fonts/DejaVuSansMono#DejaVu Sans Mono";
    public const string DefaultCodeName = "DejaVu Sans Mono";
    public const int MaximumLocalFontSetBytes = 256 * 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly FontFamily BundledFallback = new(BundledInterfaceFamily);
    private static readonly HashSet<string> ReservedFamilyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        DefaultFamilyName, DefaultCodeName, "$Default", "serif", "sans-serif", "monospace", "cursive", "fantasy",
        "system-ui", "emoji", "math", "fangsong", "ui-serif", "ui-sans-serif", "ui-monospace", "ui-rounded"
    };

    private static CuiFontProfileRegistration? _activeRegistration;
    private static IReadOnlyList<LocalFamilyMetadata> _localFamilies = [];
    private static volatile FamilySnapshot? _installedSnapshot;
    private static volatile FamilySnapshot? _combinedSnapshot;

    /// <summary>The actual installed-family collection owned by Avalonia.</summary>
    /// <remarks>Requires the Avalonia platform/font manager to be initialized.</remarks>
    public static IFontCollection InstalledFontCollection => FontManager.Current.SystemFonts;

    /// <summary>The bundled Montserrat family used as the final safe fallback.</summary>
    public static FontFamily FallbackFamily => BundledFallback;

    /// <summary>Profile id whose local collection is currently registered, or null.</summary>
    public static string? ActiveProfileId
    {
        get
        {
            lock (Gate) return _activeRegistration?.ProfileId;
        }
    }

    /// <summary>
    /// One ordered, case-insensitively deduplicated list: bundled Montserrat first,
    /// then actual installed families and current-profile 9to1-added families sorted
    /// alphabetically. The immutable index is cached; renderers should use TryResolve
    /// for constant cache lookup.
    /// </summary>
    public static IReadOnlyList<CuiFontFamilyInfo> GetFamilies() => GetSnapshot().Families;

    /// <summary>Finds metadata for an exact listed family name using the immutable index.</summary>
    public static bool TryGetFamily(string? familyName, out CuiFontFamilyInfo? family)
    {
        family = null;
        if (string.IsNullOrWhiteSpace(familyName)) return false;
        if (GetSnapshot().ByName.TryGetValue(familyName.Trim(), out var found))
        {
            family = found;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Resolves a listed family name to the concrete Avalonia FontFamily. Installed
    /// and local families carry the bundled Montserrat fallback; an unknown or missing
    /// name resolves to bundled Montserrat. Unknown strings are never interpreted as
    /// URIs or paths. This is a cached lookup, not a list construction.
    /// </summary>
    public static bool TryResolve(string? familyName, out FontFamily? fontFamily)
    {
        if (TryGetFamily(familyName, out var family) && family is not null)
        {
            fontFamily = family.FontFamily;
            return true;
        }
        fontFamily = null;
        return false;
    }

    /// <summary>Resolves a listed family, falling back safely to bundled Montserrat.</summary>
    public static FontFamily Resolve(string? familyName) =>
        TryResolve(familyName, out var family) && family is not null ? family : BundledFallback;

    /// <summary>
    /// Rebuild the application index without disposing the OS collection
    /// currently in use by active editors.
    /// </summary>
    public static IReadOnlyList<CuiFontFamilyInfo> RefreshInstalledFonts()
    {
        lock (Gate)
        {
            _installedSnapshot = null;
            _combinedSnapshot = null;
        }
        return GetFamilies();
    }

    /// <summary>
    /// Validates metadata and conflicts for a prospective set without registering it.
    /// Used before storing and again when attaching the active profile.
    /// </summary>
    public static void ValidateLocalFontSet(string profileId, IReadOnlyList<CuiValidatedFont> fonts)
    {
        ArgumentNullException.ThrowIfNull(fonts);
        _ = PrepareLocalFonts(profileId, fonts, out _);
    }

    /// <summary>Publish a new catalogue after a checked, additive import.
    /// Never replace an Avalonia collection under live text. The manager
    /// disposes all of the replaced collection's faces immediately, including
    /// the ones already used by shaped runs in open tabs.</summary>
    public static CuiFontProfileRegistration AttachLocalFonts(
        string profileId, IReadOnlyList<CuiValidatedFont> fonts)
    {
        ArgumentNullException.ThrowIfNull(fonts);
        var prepared = PrepareLocalFonts(profileId, fonts, out var metadata);
        lock (Gate)
        {
            var previous = _activeRegistration;
            if (previous is not null && (previous.ProfileId != profileId ||
                previous.Faces.Keys.Except(prepared.Select(item => item.Validated.Sha256)).Any()))
                throw new CuiFontLibraryException("FONT_STORE_CHANGED", "The active font library changed. Reopen 9to1.");
            var additions = prepared.Where(item => previous?.Faces.ContainsKey(item.Validated.Sha256) != true).ToArray();
            if (previous is not null && additions.Length == 0) return previous;
            var changed = additions.Select(item => item.FamilyName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var keys = previous?.Keys.ToList() ?? [];
            var faces = previous?.Faces.ToDictionary(pair => pair.Key, pair => pair.Value) ?? new();
            // Each generation contains only the affected families. Shared
            // weight/style faces keep their original platform memory. Synthetic
            // weights cached for an older generation cannot hide a real import.
            var key = new Uri(BuildCollectionKey(profileId).AbsoluteUri + "-" + prepared.Count);
            var families = metadata.Select(family => changed.Contains(family.Name)
                ? family with { Key = key }
                : _localFamilies.Single(item => item.Name.Equals(family.Name, StringComparison.OrdinalIgnoreCase))).ToArray();
            var names = families.Select(family => family.Name).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var owned = new List<GlyphTypeface>();
            try
            {
                var collection = new CuiLocalFontCollection(key);
                foreach (var item in additions)
                {
                    if (!collection.TryLoad(item.Validated.Content, out var loaded) || loaded is null)
                        throw new CuiFontLibraryException("FONT_INVALID", "A new font face couldn’t be activated.");
                    faces.Add(item.Validated.Sha256, loaded);
                    owned.Add(loaded);
                }
                foreach (var item in prepared)
                {
                    if (!changed.Contains(item.FamilyName) || previous is null ||
                        !previous.Faces.TryGetValue(item.Validated.Sha256, out var prior)) continue;
                    if (!collection.TryAddGlyphTypeface(prior))
                        throw new CuiFontLibraryException("FONT_STYLE_CONFLICT", "This style conflicts with another font.");
                }
                FontManager.Current.AddFontCollection(collection);
            }
            catch (Exception error)
            {
                // A failed, unpublished collection may borrow live faces.
                // Release only what this attempt actually created.
                foreach (var face in owned) face.Dispose();
                if (error is InvalidOperationException or ArgumentException)
                    throw new CuiFontLibraryException("FONT_ENGINE_UNAVAILABLE", "Couldn’t activate this font.", error);
                throw;
            }

            keys.Add(key);
            var registration = new CuiFontProfileRegistration(profileId, keys.AsReadOnly(), faces, names, DisposeRegistration);
            previous?.MarkReplaced();
            _activeRegistration = registration;
            _localFamilies = families;
            _combinedSnapshot = null;
            return registration;
        }
    }

    private static void DisposeRegistration(CuiFontProfileRegistration registration)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(_activeRegistration, registration)) return;
            _activeRegistration = null;
            _localFamilies = [];
            _combinedSnapshot = null;
            // This runs after the profile's final scene is closed. As with
            // family aliases, Avalonia can hold the same idempotent face in
            // several slots and retires it with the collection.
            foreach (var key in registration.Keys)
                FontManager.Current.RemoveFontCollection(key);
        }
    }

    private static FamilySnapshot GetSnapshot()
    {
        var cached = _combinedSnapshot;
        if (cached is not null) return cached;
        lock (Gate)
        {
            cached = _combinedSnapshot;
            if (cached is not null) return cached;
            var installed = _installedSnapshot;
            if (installed is null)
            {
                if (!TryReadInstalledSnapshot(out installed))
                {
                    // Platform-unavailable state is deliberately not cached; the next
                    // call can discover the real installed collection once Avalonia starts.
                    return BuildCombinedSnapshot(null, _localFamilies);
                }
                _installedSnapshot = installed;
            }
            cached = BuildCombinedSnapshot(installed, _localFamilies);
            _combinedSnapshot = cached;
            return cached;
        }
    }

    private static bool TryReadInstalledSnapshot(out FamilySnapshot? snapshot)
    {
        snapshot = null;
        try
        {
            var byName = new Dictionary<string, CuiFontFamilyInfo>(StringComparer.OrdinalIgnoreCase);
            var families = new List<CuiFontFamilyInfo>();
            foreach (var family in FontManager.Current.SystemFonts)
            {
                var name = NormalizeListedFamilyName(family.Name);
                if (name is null || byName.ContainsKey(name)) continue;
                var entry = CreateInstalledEntry(name, family);
                byName[name] = entry;
                families.Add(entry);
            }
            snapshot = new FamilySnapshot(
                Array.AsReadOnly(families.ToArray()),
                byName.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static FamilySnapshot BuildCombinedSnapshot(
        FamilySnapshot? installed, IReadOnlyList<LocalFamilyMetadata> local)
    {
        var byName = new Dictionary<string, CuiFontFamilyInfo>(StringComparer.OrdinalIgnoreCase);
        var defaultEntry = CreateDefaultEntry();
        byName[defaultEntry.Name] = defaultEntry;
        byName[DefaultCodeName] = new(DefaultCodeName, CuiFontOrigin.BuiltIn, false,
            new FontFamily(BundledCodeFamily), [new(FontStyle.Normal, FontWeight.Normal, FontStretch.Normal)], []);
        // A pre-existing personal import keeps its original identity. Otherwise
        // use the bundled faces consistently, including on machines with an older system copy.
        if (installed is not null)
        {
            foreach (var entry in IncludedFamilies())
                if (!local.Any(item => entry.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
                    byName.TryAdd(entry.Name, entry);
            foreach (var entry in installed.Families)
            {
                if (!byName.ContainsKey(entry.Name)) byName[entry.Name] = entry;
            }
        }
        foreach (var family in local)
        {
            var name = NormalizeListedFamilyName(family.Name);
            if (name is null || byName.ContainsKey(name)) continue;
            byName[name] = CreateLocalEntry(family);
        }
        var ordered = new List<CuiFontFamilyInfo>(byName.Count) { defaultEntry };
        ordered.AddRange(byName.Values
            .Where(entry => !entry.IsDefault)
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal));
        return new FamilySnapshot(
            Array.AsReadOnly(ordered.ToArray()),
            byName.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
    }

    private static string? NormalizeListedFamilyName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > MaximumFamilyNameLength || trimmed.IndexOfAny([',', '#']) >= 0 ||
            trimmed.Any(char.IsControl)) return null;
        return trimmed;
    }

    private sealed class FamilySnapshot(
        IReadOnlyList<CuiFontFamilyInfo> families,
        FrozenDictionary<string, CuiFontFamilyInfo> byName)
    {
        internal IReadOnlyList<CuiFontFamilyInfo> Families { get; } = families;
        internal FrozenDictionary<string, CuiFontFamilyInfo> ByName { get; } = byName;
    }

    private static CuiFontFamilyInfo CreateDefaultEntry()
    {
        var faces = new List<CuiFontTypefaceInfo>();
        try
        {
            foreach (var face in BundledFallback.FamilyTypefaces)
                faces.Add(new CuiFontTypefaceInfo(face.Style, face.Weight, face.Stretch));
        }
        catch (InvalidOperationException) { }

        return new CuiFontFamilyInfo(
            DefaultFamilyName, CuiFontOrigin.BuiltIn, true, BundledFallback,
            DistinctFaces(faces), []);
    }

    private static CuiFontFamilyInfo CreateInstalledEntry(string name, FontFamily original)
    {
        var faces = new List<CuiFontTypefaceInfo>();
        try
        {
            foreach (var face in original.FamilyTypefaces)
                faces.Add(new CuiFontTypefaceInfo(face.Style, face.Weight, face.Stretch));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException) { }

        return new CuiFontFamilyInfo(
            name, CuiFontOrigin.Installed, false, CreateFontFamily(name, null), DistinctFaces(faces), []);
    }

    private static CuiFontFamilyInfo CreateLocalEntry(LocalFamilyMetadata family) =>
        new(family.Name, CuiFontOrigin.Local, false, CreateFontFamily(family.Name, family.Key),
            family.Typefaces, family.Aliases);

    private static FontFamily CreateFontFamily(string name, Uri? localKey)
    {
        // A keyed local family and every installed family explicitly fall back to the
        // bundled Montserrat used by CUI, even in hosts without FontManagerOptions.
        if (localKey is not null)
            return new FontFamily($"{localKey.AbsoluteUri}#{name}, {BundledInterfaceFamily}");

        return new FontFamily($"{name}, {BundledInterfaceFamily}");
    }

    private static IReadOnlyList<CuiFontTypefaceInfo> DistinctFaces(IEnumerable<CuiFontTypefaceInfo> faces) =>
        faces.Distinct()
            .OrderBy(face => face.Style)
            .ThenBy(face => face.Weight)
            .ThenBy(face => face.Stretch)
            .ToArray();

    private sealed record PreparedLocalFont(
        CuiValidatedFont Validated,
        string Basename,
        string FamilyName,
        IReadOnlyList<string> Aliases,
        CuiFontTypefaceInfo Face);

    private sealed record LocalFamilyMetadata(
        string Name,
        Uri Key,
        IReadOnlyList<CuiFontTypefaceInfo> Typefaces,
        IReadOnlyList<string> Aliases);

    private static IReadOnlyList<PreparedLocalFont> PrepareLocalFonts(
        string profileId, IReadOnlyList<CuiValidatedFont> fonts, out IReadOnlyList<LocalFamilyMetadata> metadata)
    {
        ValidateProfileId(profileId);
        if (fonts.Sum(font => (long)(font?.Content.Length ?? 0)) > MaximumLocalFontSetBytes)
            throw new CuiFontLibraryException("FONT_LIBRARY_LIMIT", "Local font files exceed the 256 MiB library limit.");
        if (fonts.Count > MaximumLocalFontFiles)
        {
            throw new CuiFontLibraryException("FONT_LIBRARY_LIMIT",
                $"A profile can add at most {MaximumLocalFontFiles} local font files.");
        }

        var installedNames = ReadInstalledFamilyNames();
        var prepared = new List<PreparedLocalFont>(fonts.Count);
        var byFamilyAndFace = new Dictionary<string, Dictionary<(FontStyle, FontWeight, FontStretch), PreparedLocalFont>>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var font in fonts)
        {
            if (font is null)
                throw new CuiFontLibraryException("FONT_INVALID", "A local font entry cannot be null.");

            if (font.Content.IsEmpty || font.Content.Length > MaximumFontBytes)
                throw new CuiFontLibraryException("FONT_INVALID", "This font file is empty or too large.");
            var parsed = ParseFontBytes(font.Content, font.Basename);
            if (!string.Equals(font.Extension, parsed.Extension, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(font.Sha256, parsed.Sha256, StringComparison.Ordinal) ||
                font.SizeBytes != parsed.SizeBytes ||
                !string.Equals(font.FamilyName, parsed.FamilyName, StringComparison.Ordinal) ||
                font.Style != parsed.Style ||
                font.Weight != parsed.Weight ||
                font.Stretch != parsed.Stretch)
            {
                throw new CuiFontLibraryException("FONT_METADATA_MISMATCH",
                    $"The validated metadata for '{font.Basename}' no longer matches its bytes.");
            }

            if (ReservedFamilyNames.Contains(parsed.FamilyName))
            {
                throw new CuiFontLibraryException("FONT_FAMILY_RESERVED",
                    $"The family name '{parsed.FamilyName}' is reserved by 9to1 or generic typography.");
            }
            if (installedNames.Contains(parsed.FamilyName))
            {
                throw new CuiFontLibraryException("FONT_FAMILY_CONFLICT",
                    $"A font family named '{parsed.FamilyName}' is already installed. Choose a font with a distinct family name.");
            }

            var face = new CuiFontTypefaceInfo(parsed.Style, parsed.Weight, parsed.Stretch);
            if (!byFamilyAndFace.TryGetValue(parsed.FamilyName, out var faces))
            {
                faces = new Dictionary<(FontStyle, FontWeight, FontStretch), PreparedLocalFont>();
                byFamilyAndFace[parsed.FamilyName] = faces;
            }

            var faceKey = (parsed.Style, parsed.Weight, parsed.Stretch);
            if (faces.TryGetValue(faceKey, out var existing))
            {
                if (string.Equals(existing.Validated.Sha256, parsed.Sha256, StringComparison.Ordinal))
                    continue;
                throw new CuiFontLibraryException("FONT_STYLE_CONFLICT",
                    $"'{parsed.FamilyName}' already has a local {parsed.Style} {parsed.Weight} {parsed.Stretch} face from different bytes.");
            }

            var normalized = new CuiValidatedFont(
                font.Basename, parsed.Extension, parsed.Sha256, parsed.SizeBytes, parsed.FamilyName,
                parsed.Aliases, parsed.Style, parsed.Weight, parsed.Stretch, font.Content);
            var item = new PreparedLocalFont(
                normalized, font.Basename, parsed.FamilyName, parsed.Aliases, face);
            faces[faceKey] = item;
            prepared.Add(item);
        }

        var key = BuildCollectionKey(profileId);
        metadata = prepared
            .GroupBy(item => item.FamilyName, StringComparer.OrdinalIgnoreCase)
            .Select(group => new LocalFamilyMetadata(
                group.Key,
                key,
                DistinctFaces(group.Select(item => item.Face)),
                group.SelectMany(item => item.Aliases)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(name => name, StringComparer.Ordinal)
                    .ToArray()))
            .ToArray();
        return prepared;
    }

    private static HashSet<string> ReadInstalledFamilyNames()
    {
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var family in FontManager.Current.SystemFonts)
            {
                var name = family.Name?.Trim();
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
            }
            return names;
        }
        catch (InvalidOperationException ex)
        {
            throw new CuiFontLibraryException("FONT_ENGINE_UNAVAILABLE",
                "Avalonia's font engine is not initialized yet.", ex);
        }
    }

    private static Uri BuildCollectionKey(string profileId)
    {
        ValidateProfileId(profileId);
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profileId)));
        return new Uri($"fonts:9to1-local-{digest[..32]}", UriKind.Absolute);
    }

    private static void ValidateProfileId(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId) || profileId.Length > 256 ||
            profileId.Any(char.IsControl))
        {
            throw new CuiFontLibraryException("FONT_PROFILE_INVALID",
                "A non-empty printable profile id of at most 256 characters is required.");
        }
    }
}
