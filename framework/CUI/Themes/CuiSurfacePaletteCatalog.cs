// CUI Surface Palette — ported from SurfacePaletteCatalog.cs.
// Original source: 9to1 Workspace/shared/src/Haven.Desktop/Controls/SurfacePaletteCatalog.cs
//
// The single editable colour catalogue for CUI surfaces. Product-specific
// hues live in Hues; the four CUI brightness appearances are
// assembled in For(surface, appearance). Adding or restyling a surface should only
// require changing this file.

using Avalonia.Media;

namespace CakeOS.Cui.Themes;

/// <summary>
/// Maps a named surface to its hue anchors.
/// </summary>
public sealed record CuiSurfaceHue(
    string Tide,
    string Accent,
    string Secondary,
    string Strong,
    string Soft,
    string Ink = "#FFFFFFFF");

/// <summary>
/// A fully resolved semantic colour palette for one surface × appearance × theme combination.
/// </summary>
public sealed record CuiPalette(
    Color TideBase,
    Color TideColour,
    Color Accent,
    Color AccentSecondary,
    Color AccentStrong,
    Color AccentSoft,
    Color AccentInk,
    Color Text,
    Color TextSoft,
    Color Muted,
    Color Muted2,
    Color Panel,
    Color Panel2,
    Color Panel3,
    Color PanelHover,
    Color Line,
    Color LineStrong,
    Color Button,
    Color ButtonHover,
    Color ButtonPressed,
    Color Focus,
    Color AccentBorder,
    Color Attention,
    Color AttentionBorder,
    CuiTheme Theme = CuiTheme.Glow,
    Color? SurfaceAccent = null)
{
    internal CuiGlowMaterialOrigin? GlowOrigin { get; init; }
    internal bool HasExplicitAccent { get; init; }
    public CuiGlowFieldBrush? GlowField { get; init; }
    /// <summary>Ink for an opaque primitive button, using existing palette roles only.</summary>
    public Color ButtonForeground => ResolveButtonForeground(Button);
    public Color ButtonHoverForeground => ResolveButtonForeground(ButtonHover);
    public Color ButtonPressedForeground => ResolveButtonForeground(ButtonPressed);

    private Color ResolveButtonForeground(Color background)
    {
        // Translucent states require their actual backing surface. Preserve the
        // existing text role rather than treating alpha as an opaque colour.
        if (background.A != 255 || CuiContrast.Ratio(Text, background) >= 4.5d)
            return Text;
        return CuiContrast.Ratio(AccentInk, background) > CuiContrast.Ratio(Text, background)
            ? AccentInk : Text;
    }

    /// <summary>The live three-tier gradient palette for the active page.</summary>
    public CuiAccentPalette AccentPalette => CuiAccentPalette.FromAnchors(
        Accent,
        AccentSecondary,
        AccentStrong,
        AccentInk,
        AccentSoft,
        Panel);
}

/// <summary>
/// The single editable colour catalogue for CUI surfaces. Maps surface × appearance × theme
/// to a fully resolved semantic palette consumed by the CUI theme resource applier.
/// </summary>
public static class CuiSurfacePaletteCatalog
{
    // Surface hue definitions ported from original Haven source.
    // Each surface has: Tide, Accent, Secondary, Strong, Soft, Ink.
    private static readonly IReadOnlyDictionary<string, CuiSurfaceHue> Hues =
        new Dictionary<string, CuiSurfaceHue>(StringComparer.OrdinalIgnoreCase)
        {
            ["Home"] = Hue("#FF171D4A", "#FF3527FF", "#FF5868FF", "#FF2115C7", "#FF202750"),
            ["Chat"] = Hue("#FF171D4A", "#FF3527FF", "#FF5868FF", "#FF2115C7", "#FF202750"),
            ["Study"] = Hue("#FF17194A", "#FF3927FF", "#FF695CFF", "#FF2416C7", "#FF22244F"),
            ["Tasks"] = Hue("#FF4A1D0E", "#FFFF5B19", "#FFFF7C43", "#FFC83A00", "#FF482518"),
            ["Studio"] = Hue("#FF102B3A", "#FF19B8FF", "#FF62CEFF", "#FF007CB7", "#FF173342"),
            ["Browse"] = Hue("#FF10273A", "#FF168FEA", "#FF59B5FF", "#FF075C9C", "#FF193246"),
            ["Plan"] = Hue("#FF3C270F", "#FFFFA11A", "#FFFFBE5C", "#FFB96B00", "#FF42331B"),
            ["Automations"] = Hue("#FF3C270F", "#FFFFA11A", "#FFFFBE5C", "#FFB96B00", "#FF42331B"),
            ["Terminal"] = Hue("#FF102B3A", "#FF19B8FF", "#FF62CEFF", "#FF007CB7", "#FF173342"),
            ["Training"] = Hue("#FFDCCBFA", "#FF8254CB", "#FFA27BDD", "#FF56308F", "#FFEDE4FC"),
            ["Imagine"] = Hue("#FFE6C9F8", "#FFA34EC4", "#FFC37BDD", "#FF702B8C", "#FFF2E1FA"),
            ["Present"] = Hue("#FFFFCAB7", "#FFE65F42", "#FFF08D74", "#FF9E3824", "#FFFFE5DC"),
            ["Data"] = Hue("#FFC7E2DD", "#FF268B7B", "#FF62B4A6", "#FF155F53", "#FFDCF0EC"),
            ["Vision"] = Hue("#FFD2CDF0", "#FF6554B3", "#FF8E80CC", "#FF423383", "#FFE7E4F7"),
            ["Play"] = Hue("#FFCFEACB", "#FF3E9A55", "#FF72BC81", "#FF236A35", "#FFE1F2DE"),
            ["Translate"] = Hue("#FFCDDEF5", "#FF3D70BE", "#FF7198D3", "#FF274F8A", "#FFE2EAF8"),
            ["Launcher"] = Hue("#FFDCCEF0", "#FF8055B4", "#FFA17AC8", "#FF56377F", "#FFEDE5F6"),
            ["Go"] = Hue("#FF171D4A", "#FF3527FF", "#FF4658FF", "#FF2115C7", "#FF202750"),
            ["Spaces"] = Hue("#FF221A4A", "#FF9D5CFF", "#FFB87EFF", "#FF6E2BC7", "#FF29224F"),
            ["Boards"] = Hue("#FF251940", "#FF7026D9", "#FF8F56E1", "#FF541CA3", "#FFEADEF9"),
            ["Maps"] = Hue("#FF10271E", "#FF2FBF7F", "#FF6BD9A4", "#FF12855A", "#FF17342A"),
            ["Dashboard"] = Hue("#FF171D4A", "#FF3527FF", "#FF5868FF", "#FF2115C7", "#FF202750"),
        };

    /// <summary>Default accent override state — set by the personalisation system.</summary>
    public static bool OverrideAccent { get; set; }

    /// <summary>Active accent override colour — set by the personalisation system.</summary>
    public static CuiAccentColour? AccentOverride { get; set; }

    /// <summary>Active canonical theme — set by the personalisation system.</summary>
    public static CuiTheme ActiveTheme { get; set; } = CuiTheme.Professional;

    /// <summary>
    /// Resolves a full palette for the given surface and appearance, applying the current
    /// theme expression and accent override logic.
    /// </summary>
    public static CuiPalette For(string surface, CuiAppearance appearance) =>
        For(surface, appearance, ActiveTheme);

    /// <summary>Compatibility entry point for existing personalisation callers.</summary>
    public static CuiPalette For(string surface, CuiAppearance appearance, CuiTheme themeOverride) =>
        ForCore(surface, appearance, themeOverride,
            OverrideAccent && AccentOverride is { } colour ? CuiAccentCatalog.Resolve(colour, appearance) : null);

    /// <summary>
    /// Resolves a scoped preference without reading or mutating global accent state.
    /// Null preserves the owning app's default. A chosen colour remains an anchor:
    /// the theme and appearance still own gradients, surfaces and interaction states.
    /// </summary>
    public static CuiPalette For(string surface, CuiAppearance appearance, CuiTheme themeOverride, string? accentColour) =>
        ForCore(surface, appearance, themeOverride, accentColour is null ? null : ColourAnchors(accentColour));

    /// <summary>
    /// Resolves an app-owned scope without substituting its surface. App identity
    /// selects the default accent; explicit Home overrides still take precedence.
    /// </summary>
    public static CuiPalette For(string surface, CuiAppearance appearance, CuiTheme themeOverride,
        string? accentColour, string? owningAppId) =>
        ForCore(surface, appearance, themeOverride, accentColour is null ? null : ColourAnchors(accentColour), owningAppId);

    private static CuiPalette ForCore(string surface, CuiAppearance appearance, CuiTheme theme,
        CuiAccentAnchorSet? accentOverride, string? owningAppId = null)
    {
        if (!Enum.IsDefined(appearance)) throw new ArgumentOutOfRangeException(nameof(appearance));
        var hue = Hues.TryGetValue(surface, out var configured) ? configured : Hues["Home"];
        // An explicit owning app identity owns its accent. Only when no owner is supplied
        // do we infer from the surface. Professional's unknown/absent owner falls back to
        // blue below; other themes retain their historical surface inference for compatibility.
        var appColour = owningAppId is null
            ? CuiAppAccentCatalog.Find(surface)?.Colour
            : CuiAppAccentCatalog.Find(owningAppId)?.Colour
                ?? (theme == CuiTheme.Professional ? null : CuiAppAccentCatalog.Find(surface)?.Colour);
        var atlasApp = CuiGlowAppAccentCatalog.Find(owningAppId ?? surface)
            ?? CuiGlowAppAccentCatalog.Find(surface);
        // V7.7.2 resolves the default Games action colour independently of its
        // material, including Professional. Explicit global/per-app overrides still win.
        var professionalGames = theme == CuiTheme.Professional && atlasApp?.AppId == "app.games";
        // The Frosted Glass / Metallic / Western presets keep the Atlas app
        // anchors (their design contract, CuiPresetSurfaceTests): switching
        // material must not change an app's default accent identity.
        var presetUsesAtlasAnchors = theme is CuiTheme.FrostedGlass or CuiTheme.Metallic or CuiTheme.Western;
        if (theme == CuiTheme.Glow || professionalGames || presetUsesAtlasAnchors)
            appColour = atlasApp?.Colour ?? appColour;
        // Professional has no app-specific default accent for unknown/no-app surfaces;
        // use the existing canonical blue anchors instead of the legacy surface hue
        // (e.g. Spaces purple). This is palette resolution only: explicit Home
        // accent overrides and persisted preference modes remain untouched.
        var anchors = accentOverride
            ?? (theme == CuiTheme.Cinematic ? ColourAnchors("#FFF12A") : null)
            ?? (appColour is null
                ? (theme == CuiTheme.Professional ? ColourAnchors("#2563EB") : null)
                : ColourAnchors(appColour));
        var accent = anchors?.Primary ?? Color.Parse(hue.Accent);
        var secondary = anchors?.Secondary ?? Color.Parse(hue.Secondary);
        var strong = anchors?.Strong ?? Color.Parse(hue.Strong);
        var soft = anchors?.Soft ?? Color.Parse(hue.Soft);
        var appIdentity = CuiAppAccentCatalog.Find(owningAppId ?? surface)?.AppId;
        // Boards' default Glow background is a muted red-violet. This is a
        // surface identity, not an action accent or a saved user preference.
        // Explicit user accents retain their complete existing derivation.
        Color? surfaceAccent = theme == CuiTheme.Glow && appIdentity == "app.boards" && accentOverride is null
            ? Blend(accent, Colors.Red, .24) : null;
        if (anchors is not null)
            hue = hue with { Tide = Blend(Colors.White, surfaceAccent ?? accent, .28).ToString() };
        var palette = Assemble(hue, appearance, theme, accent, secondary, strong, soft, surfaceAccent)
            with { HasExplicitAccent = accentOverride is not null };
        if (theme == CuiTheme.Cinematic)
            return Comic(palette with { Accent = accent, AccentSecondary = secondary, AccentStrong = strong },
                appearance, accentOverride is not null);
        if (theme is CuiTheme.Playful or CuiTheme.FrostedGlass)
            return ReferenceMaterial(palette, appearance, accent);
        // The general dark palette swaps in a lightened secondary tint.
        // Professional derives its own solid action tones from the actual
        // chosen colour. A lightened blend loses chroma before that step.
        if (theme == CuiTheme.Professional) palette = palette with { Accent = accent };
        if (theme != CuiTheme.Glow) return Express(palette, appearance);
        if (appearance is CuiAppearance.Bright or CuiAppearance.Dark)
            return CuiAtlasGlowMaterial.Resolve(palette, appearance, accent);
        return appearance is CuiAppearance.Dark or CuiAppearance.SuperDark
            ? GlowDark(palette, appearance, surfaceAccent ?? accent) : palette;
    }

    // Atlas v5 buildGlowMaterial: the interface field keeps the scoped hue but caps
    // saturation. Action accents remain independent; a dark page is not an accent fill.
    private static CuiPalette GlowDark(CuiPalette palette, CuiAppearance appearance, Color surfaceAccent)
    {
        var hue = surfaceAccent.ToHsl();
        var saturation = hue.S < .025 ? 0 : Math.Min(.42, hue.S * .43);
        var scale = appearance == CuiAppearance.SuperDark ? .86 : 1.0;
        var secondaryInk = Color.Parse("#C7BDB6");
        Color Tone(double lightness) => CuiContrast.EnsureForegroundContrast(
            new HslColor(1, hue.H, saturation, lightness * scale).ToRgb(), secondaryInk, 4.6);
        return palette with
        {
            TideBase = Tone(.09), TideColour = Tone(.19), Panel = Tone(.13),
            Panel2 = Tone(.16), Panel3 = Tone(.10), PanelHover = Tone(.19),
            Button = Tone(.16), ButtonHover = Tone(.19), ButtonPressed = Tone(.13),
            Text = Colors.White, TextSoft = Color.Parse("#DED5CF"),
            Muted = secondaryInk, Muted2 = secondaryInk,
            Line = Blend(Tone(.13), secondaryInk, .17), LineStrong = Blend(Tone(.13), secondaryInk, .32)
        };
    }

    private static CuiAccentAnchorSet ColourAnchors(string value)
    {
        if (value.Length != 7 || value[0] != '#' || !value.AsSpan(1).ToArray().All(Uri.IsHexDigit))
            throw new ArgumentException("An accent colour must use #RRGGBB.", nameof(value));
        var colour = Color.Parse(value);
        return new(colour, Blend(colour, Colors.White, .22), Blend(colour, Colors.Black, .25),
            Blend(colour, Colors.White, .85));
    }

    private static CuiPalette Assemble(
        CuiSurfaceHue hue,
        CuiAppearance appearance,
        CuiTheme theme,
        Color accent,
        Color secondary,
        Color strong,
        Color soft,
        Color? surfaceAccent)
    {
        var surface = surfaceAccent ?? accent;
        if (appearance == CuiAppearance.SuperBright)
        {
            var superBrightTide = Blend(Colors.White, Color.Parse(hue.Tide), 0.62);
            var superBrightSoft = Blend(Colors.White, soft, 0.70);
            return new CuiPalette(
                Color.Parse("#FFFCFEFC"), superBrightTide, accent, secondary, strong, superBrightSoft, Color.Parse(hue.Ink),
                Color.Parse("#FF050607"), Color.Parse("#FF353A3E"), Color.Parse("#FF5D6469"), Color.Parse("#FF4B5257"),
                Color.Parse("#FFFFFFFF"), Color.Parse("#FFF8FAF8"), Color.Parse("#FFF1F5F2"), Color.Parse("#FFE9F0EB"),
                Color.Parse("#FFC8D2CA"), Color.Parse("#FFA9B7AC"), superBrightSoft, Blend(superBrightSoft, secondary, 0.28),
                Blend(superBrightSoft, secondary, 0.48), WithAlpha(accent, 0xB8), WithAlpha(accent, 0x94),
                Color.Parse("#FFFFF59B"), Color.Parse("#FFD7C92B"), theme, surfaceAccent);
        }

        if (appearance == CuiAppearance.Bright)
        {
            return new CuiPalette(
                Colors.White, Color.Parse(hue.Tide), accent, secondary, strong, soft, Color.Parse(hue.Ink),
                Color.Parse("#FF111111"), Color.Parse("#FF4F565A"), Color.Parse("#FF73797D"), Color.Parse("#FF60676B"),
                Color.Parse("#F5FFFFFF"), Color.Parse("#EBFFFFFF"), Color.Parse("#FFF5F7F5"), Color.Parse("#FFF0F4F1"),
                Color.Parse("#FFDDE4DE"), Color.Parse("#FFBFCAC1"), soft, Blend(soft, secondary, 0.24),
                Blend(soft, secondary, 0.42), WithAlpha(accent, 0x99), WithAlpha(accent, 0x80),
                Color.Parse("#FFFFF9A8"), Color.Parse("#FFE4DF52"), theme, surfaceAccent);
        }

        if (appearance == CuiAppearance.Dark)
        {
            var darkTide = Blend(Color.Parse("#FF0B0E17"), surface, 0.27);
            var darkSoft = Blend(Color.Parse("#FF171A2A"), accent, 0.22);
            var darkPanel = Blend(Color.Parse("#FF161A2A"), surface, 0.09);
            var darkPanel2 = Blend(Color.Parse("#FF1C2238"), surface, 0.14);
            var darkPanel3 = Blend(Color.Parse("#FF232A45"), surface, 0.18);
            var darkHover = Blend(Color.Parse("#FF2A3354"), surface, 0.22);
            return new CuiPalette(
                Color.Parse("#FF0B0E17"), darkTide, secondary, accent, strong, darkSoft, Color.Parse("#FFFFFFFF"),
                Color.Parse("#FFF8F8FC"), Color.Parse("#FFD5D7E4"), Color.Parse("#FFA7ABC0"), Color.Parse("#FF858BA4"),
                WithAlpha(darkPanel, 0xF5), WithAlpha(darkPanel2, 0xF0), darkPanel3, darkHover,
                Color.Parse("#FF323B5E"), Color.Parse("#FF505B82"), darkSoft, Blend(darkSoft, accent, 0.25),
                Blend(darkSoft, accent, 0.45), WithAlpha(secondary, 0xCC), WithAlpha(secondary, 0xA0),
                Color.Parse("#FF45451E"), Color.Parse("#FFB9B54C"), theme, surfaceAccent);
        }

        // SuperDark
        var superDarkBase = Color.Parse("#FF06090D");
        var superDarkTide = Blend(Color.Parse("#FF0B0E18"), surface, 0.25);
        var superDarkSoft = Blend(Color.Parse("#FF121526"), accent, 0.20);
        var superDarkPanel = Blend(Color.Parse("#FF0C0F1A"), surface, 0.10);
        var superDarkPanel2 = Blend(Color.Parse("#FF121628"), surface, 0.15);
        var superDarkPanel3 = Blend(Color.Parse("#FF191E34"), surface, 0.20);
        var superDarkHover = Blend(Color.Parse("#FF222941"), surface, 0.24);
        return new CuiPalette(
            superDarkBase, superDarkTide, secondary, accent, strong, superDarkSoft, Color.Parse("#FF020705"),
            Color.Parse("#FFF9F9FD"), Color.Parse("#FFD6D8E6"), Color.Parse("#FFA9AEC4"), Color.Parse("#FF8990AA"),
            WithAlpha(superDarkPanel, 0xF5), WithAlpha(superDarkPanel2, 0xF5), superDarkPanel3, superDarkHover,
            Color.Parse("#FF2D3551"), Color.Parse("#FF4A5577"), superDarkSoft, Blend(superDarkSoft, accent, 0.22),
            Blend(superDarkSoft, accent, 0.40), WithAlpha(secondary, 0xD8), WithAlpha(secondary, 0xA8),
            Color.Parse("#FF363611"), Color.Parse("#FFC9C343"), theme, surfaceAccent);
    }

    /// <summary>
    /// Applies one non-Glow theme's interaction language to an assembled
    /// palette: how hover, press and selection react, how glassy surfaces are,
    /// and how strongly borders read. Glow never passes through here so the
    /// default appearance stays byte-identical to its baseline.
    /// </summary>
    private static CuiPalette Express(CuiPalette palette, CuiAppearance appearance)
    {
        var isDark = appearance is CuiAppearance.Dark or CuiAppearance.SuperDark;
        return palette.Theme switch
        {
            CuiTheme.Bubble when !isDark => FinishPreset(palette with
            {
                // Bubble Light: airy sky-pastel canvas, milky raised cards with specular white rims,
                // and crisp deep navy ink (matching the Bubble reference).
                TideBase = Color.Parse("#E2EEF9"), TideColour = Blend(Color.Parse("#EDF5FC"), palette.Accent, .05),
                Panel = Color.Parse("#E0FFFFFF"), Panel2 = Color.Parse("#EEFFFFFF"), Panel3 = Color.Parse("#F4F9FD"),
                PanelHover = Blend(Color.Parse("#EEF5FD"), palette.Accent, .08),
                Text = Color.Parse("#11253D"), TextSoft = Color.Parse("#48607A"), Muted = Color.Parse("#48607A"),
                Muted2 = Color.Parse("#566E88"), Line = Color.Parse("#CCFFFFFF"), LineStrong = Color.Parse("#88B2CCE8"),
                Button = Color.Parse("#EAFFFFFF"), ButtonHover = Blend(Color.Parse("#F5FAFF"), palette.Accent, .08),
                ButtonPressed = Blend(Color.Parse("#DCEBFA"), palette.Accent, .14)
            }),
            CuiTheme.Bubble => FinishPreset(palette with
            {
                // Bubble Dark: deep twilight-blue gradient canvas, soft translucent raised cards,
                // luminous pale-blue rims, and crisp light ink.
                TideBase = Color.Parse("#121B2B"), TideColour = Blend(Color.Parse("#1A2740"), palette.Accent, .08),
                Panel = Color.Parse("#CC1F2D45"), Panel2 = Color.Parse("#DC283A57"), Panel3 = Color.Parse("#162134"),
                PanelHover = Blend(Color.Parse("#2B3F5E"), Colors.White, .08),
                Text = Color.Parse("#F2F7FF"), TextSoft = Color.Parse("#AFC5E0"),
                Muted = Color.Parse("#AFC5E0"), Muted2 = Color.Parse("#9BB4D4"),
                Line = Color.Parse("#36B8D6FF"), LineStrong = Color.Parse("#668EB2DF"),
                Button = Color.Parse("#D8263754"), ButtonHover = Blend(Color.Parse("#30466B"), Colors.White, .07),
                ButtonPressed = Blend(Color.Parse("#1E2D47"), Colors.Black, .10)
            }),
            CuiTheme.Retro => Retro(palette, appearance),
            CuiTheme.Professional => Professional(palette, appearance),
            CuiTheme.Metallic => Metallic(palette, appearance),
            CuiTheme.Western => Western(palette, appearance),
            _ => palette
        };
    }

    // Comic: bold high-energy arcade/comic aesthetic (deep saturated indigo + crisp white frames +
    // electric comic-yellow highlights in Dark; warm sunlit comic paper + bold ink outlines in Light).
    private static CuiPalette Comic(CuiPalette palette, CuiAppearance appearance, bool hasOverride)
    {
        var dark = appearance is CuiAppearance.Dark or CuiAppearance.SuperDark;
        var canvas = Color.Parse(appearance switch
        {
            CuiAppearance.SuperDark => "#140D33", CuiAppearance.Dark => "#231759",
            CuiAppearance.SuperBright => "#FFFDF5", _ => "#FFF4DA"
        });
        var accentWash = Color.Parse(dark ? "#362385" : "#FFE2A3");
        var raised = Color.Parse(dark ? "#432E99" : "#FFF0C4");
        var basePanel = Color.Parse(dark ? "#312174" : "#FFFFFF");
        var text = Color.Parse(dark ? "#FFFFFF" : "#11131D");
        var muted = Color.Parse(dark ? "#D6CFFF" : "#3E435A");
        var outline = Color.Parse(dark ? "#88FFFFFF" : "#FF151828");
        var outlineStrong = Color.Parse(dark ? "#E8FFFFFF" : "#FF0B0D18");
        var secondary = hasOverride ? palette.AccentSecondary : Color.Parse(dark ? "#F5FF26" : "#1B56E8");
        var focus = CuiContrast.EnsureForegroundContrast(secondary, basePanel, 3);
        return FinishPreset(palette with
        {
            TideBase = canvas, TideColour = Blend(canvas, accentWash, .55),
            Panel = basePanel, Panel2 = raised, Panel3 = accentWash, PanelHover = Blend(basePanel, raised, .75),
            Text = text, TextSoft = muted, Muted = muted, Muted2 = muted,
            Line = outline, LineStrong = outlineStrong,
            Button = raised, ButtonHover = Blend(raised, palette.Accent, dark ? .24 : .28),
            ButtonPressed = Blend(raised, palette.Accent, dark ? .36 : .42),
            AccentSecondary = secondary, AccentSoft = Blend(raised, palette.Accent, hasOverride ? .24 : .16),
            Attention = Color.Parse(dark ? "#543B14" : "#FFE59E"),
            AttentionBorder = Color.Parse(dark ? "#FFE066" : "#151828")
        }) with { Focus = focus };
    }

    // CUI Professional owns the hierarchy across platforms: a quiet stage,
    // distinct working panels and lifted floating surfaces. No platform material
    // or native theme is the visual source of these roles.
    private static CuiPalette Professional(CuiPalette palette, CuiAppearance appearance)
    {
        var dark = appearance is CuiAppearance.Dark or CuiAppearance.SuperDark;
        var deep = appearance == CuiAppearance.SuperDark;
        var white = appearance == CuiAppearance.SuperBright;
        var accent = palette.Accent;
        // Professional has one neutral reading surface, a slightly raised
        // surround and a separate control tone. Reflect a small amount of
        // the resolved user accent once when this palette is constructed.
        Color Surface(string value, double mix) => Blend(Color.Parse(value), accent, mix);
        var background = Surface(dark ? deep ? "#111111" : "#1B1B1B" : white ? "#FFFFFF" : "#F3F4F6", .007);
        var panel = Surface(dark ? deep ? "#1A1A1A" : "#232323" : white ? "#F2F3F6" : "#FFFFFF", dark ? .014 : .005);
        var panel2 = Surface(dark ? deep ? "#242424" : "#2C2C2C" : white ? "#E8EAF0" : "#E7E9EF", .016);
        var text = Color.Parse(dark ? deep ? "#F0F0F0" : "#E2E2E2" : "#1C1C1C");
        var muted = Color.Parse(dark ? "#B0B0B0" : "#55575C");
        return palette with
        {
            TideBase = background, TideColour = background,
            Accent = accent, AccentSecondary = accent, AccentStrong = accent,
            AccentSoft = Blend(panel, accent, dark ? .20 : .14),
            AccentInk = CuiContrast.Ratio(Colors.Black, accent) >= CuiContrast.Ratio(Colors.White, accent) ? Colors.Black : Colors.White,
            Text = text, TextSoft = muted, Muted = muted,
            Muted2 = Color.Parse(dark ? "#A2A2A2" : "#646464"),
            Panel = panel, Panel2 = panel2, Panel3 = background,
            PanelHover = Surface(dark ? deep ? "#303030" : "#3A3A3A" : "#E2E4EC", .026),
            Line = dark
                ? Color.FromArgb(deep ? (byte)0x55 : (byte)0x66, 0x80, 0x84, 0x90)
                : Color.FromArgb(0x66, 0x94, 0x9C, 0xAA),
            LineStrong = Color.Parse(dark ? "#626262" : "#9CA2AE"),
            Button = panel2, ButtonHover = Surface(dark ? "#3B3B3B" : "#E2E2E1", .024),
            ButtonPressed = Surface(dark ? "#424242" : "#DCDCD9", .04),
            Focus = CuiContrast.EnsureForegroundContrast(accent, panel, 3), AccentBorder = accent
        };
    }

    // Atlas v6 buildReferenceMaterial: material lightness belongs to the theme,
    // while the user's app/global accent supplies hue independently in both modes.
    private static CuiPalette ReferenceMaterial(CuiPalette palette, CuiAppearance appearance, Color accent)
    {
        var light = appearance is CuiAppearance.Bright or CuiAppearance.SuperBright;
        var frosted = palette.Theme == CuiTheme.FrostedGlass;
        var hue = accent.ToHsl();
        Color Tone(double saturation, double level, double alpha = 1) =>
            new HslColor(alpha, hue.H, hue.S * saturation, level).ToRgb();
        // Brightness extremes must actually shift the stage: SuperBright
        // lightens and SuperDark deepens the canvas (panels composite over it).
        if (frosted)
        {
            // Frosted Glass: pastel-aurora milk glass in Light (Chats reference),
            // warm atmospheric smoked glass with crisp specular rims in Dark (Hi Robbie reference).
            var frostedCanvas = light
                ? appearance == CuiAppearance.SuperBright ? Color.Parse("#FAF7FC") : Blend(Color.Parse("#F3ECFA"), accent, .04)
                : appearance == CuiAppearance.SuperDark ? Color.Parse("#14100F") : Blend(Color.Parse("#1F1815"), accent, .06);
            var frostedAmbient = light
                ? Blend(Color.Parse("#F8EEE7"), accent, .06)
                : Blend(Color.Parse("#3A2920"), accent, .14);
            var frostedPanel = light ? Color.FromArgb(0xB4, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF);
            var frostedRaised = light ? Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF);
            var frostedInset = light ? Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF);
            var frostedText = light ? Color.Parse("#161522") : Color.Parse("#FFFFFF");
            var frostedMuted = light ? Color.Parse("#59556E") : Color.Parse("#D6CEC9");
            var frostedLine = light ? Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);
            var frostedLineStrong = light ? Color.FromArgb(0x74, 0x8F, 0x86, 0xA8) : Color.FromArgb(0x5E, 0xFF, 0xFF, 0xFF);
            var frostedComposited = Blend(frostedCanvas, Color.FromRgb(frostedPanel.R, frostedPanel.G, frostedPanel.B), frostedPanel.A / 255d);
            return FinishPreset(palette with
            {
                TideBase = frostedCanvas, TideColour = frostedAmbient,
                Panel = frostedPanel, Panel2 = frostedRaised, Panel3 = frostedInset,
                PanelHover = light ? Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x4A, 0xFF, 0xFF, 0xFF),
                Text = frostedText, TextSoft = frostedMuted, Muted = frostedMuted, Muted2 = frostedMuted,
                Line = frostedLine, LineStrong = frostedLineStrong,
                Button = frostedRaised,
                ButtonHover = light ? Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF),
                ButtonPressed = light ? Color.FromArgb(0xCC, 0xF0, 0xEB, 0xFA) : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF),
                AccentSoft = Blend(frostedComposited, accent, light ? .18 : .28),
                Focus = CuiContrast.EnsureForegroundContrast(accent, frostedComposited, 3)
            });
        }
        var canvasLevel = appearance switch
        {
            CuiAppearance.SuperBright => frosted ? .975 : .96,
            CuiAppearance.SuperDark => frosted ? .09 : .13,
            _ => light ? frosted ? .94 : .925 : frosted ? .125 : .18
        };
        var canvas = frosted ? Tone(light ? .19 : .20, canvasLevel)
            : Tone(light ? .20 : .24, canvasLevel);
        var panel = frosted ? Tone(light ? .10 : .14, light ? .995 : .47, light ? .48 : .22)
            : Tone(light ? .18 : .25, light ? .975 : .115, .92);
        var raised = frosted ? Tone(light ? .12 : .13, light ? .99 : .58, light ? .67 : .25)
            : Tone(light ? .32 : .22, light ? .865 : .235, .94);
        var inset = frosted ? Tone(light ? .08 : .12, light ? .995 : .68, light ? .30 : .12)
            : Tone(.26, light ? .89 : .105);
        var ambient = frosted ? Tone(light ? .64 : .44, light ? .835 : .27)
            : Tone(light ? .48 : .38, light ? .82 : .285);
        var surfaces = new[] { canvas, panel, raised, inset, ambient }
            .Select(colour => Blend(canvas, colour, colour.A / 255d)).ToArray();
        Color Ink(Color colour, double ratio) => CuiContrast.EnsureForegroundContrast(colour,
            surfaces.MinBy(surface => CuiContrast.Ratio(colour, surface)), ratio);
        var text = Ink(frosted ? Tone(light ? .25 : .10, light ? .125 : .97)
            : Tone(light ? .30 : .14, light ? .13 : .95), 7);
        var muted = Ink(frosted ? Tone(light ? .16 : .12, light ? .29 : .86)
            : Tone(light ? .20 : .18, light ? .32 : .80), 4.6);
        var subtle = Ink(frosted ? Tone(light ? .14 : .10, light ? .35 : .80)
            : Tone(light ? .17 : .16, light ? .38 : .74), 4.6);
        var control = Blend(canvas, raised, raised.A / 255d);
        return FinishPreset(palette with
        {
            TideBase = canvas, TideColour = ambient, Panel = panel, Panel2 = raised, Panel3 = inset,
            PanelHover = Blend(control, light ? Colors.Black : Colors.White, .06),
            Text = text, TextSoft = muted, Muted = muted, Muted2 = subtle,
            Line = Colors.Transparent, LineStrong = Blend(canvas, muted, .40),
            Button = control, ButtonHover = Blend(control, light ? Colors.Black : Colors.White, .06),
            ButtonPressed = Blend(control, accent, .16), AccentSoft = Blend(canvas, accent, light ? .12 : .18)
        });
    }

    // Cool, compact surfaces. Keep the user’s accent for actions and selection.
    private static CuiPalette Retro(CuiPalette palette, CuiAppearance appearance)
    {
        var dark = appearance is CuiAppearance.Dark or CuiAppearance.SuperDark;
        var canvas = Color.Parse(appearance switch
        {
            CuiAppearance.SuperDark => "#0D0E11",
            CuiAppearance.Dark => "#16171A",
            CuiAppearance.SuperBright => "#FFFFFF",
            _ => "#F7F8FA"
        });
        var panel = Color.Parse(dark ? "#1D1E22" : "#EFF0F3");
        var raised = Color.Parse(dark ? "#26272C" : "#E6E8EC");
        var inset = Blend(canvas, dark ? Colors.Black : Colors.White, dark ? .16 : .45);
        var ink = Color.Parse(dark ? "#ECECF0" : "#202127");
        var hover = Blend(raised, ink, .05);
        var muted = CuiContrast.EnsureForegroundContrast(Color.Parse(dark ? "#A6A8B1" : "#565966"), hover, 4.5);
        return FinishPreset(palette with
        {
            TideBase = canvas, TideColour = inset,
            Panel = panel, Panel2 = raised, Panel3 = inset, PanelHover = hover,
            Text = ink, TextSoft = muted, Muted = muted, Muted2 = muted,
            Line = Blend(panel, muted, .22), LineStrong = Blend(panel, muted, .48),
            Button = raised, ButtonHover = hover, ButtonPressed = Blend(raised, ink, .10),
            AccentSoft = Blend(panel, palette.Accent, dark ? .18 : .12)
        });
    }

    private static CuiPalette Metallic(CuiPalette palette, CuiAppearance appearance)
    {
        var dark = appearance is CuiAppearance.Dark or CuiAppearance.SuperDark;
        var deep = appearance == CuiAppearance.SuperDark;
        var white = appearance == CuiAppearance.SuperBright;
        // Atlas V8 Metallic tokens: dark bg #202226 / panel #303337 / panel2 #45484d /
        // inset #17191c / border #696d74; light bg #e8e9eb / panel #f6f7f8 / panel2 #d8dadd.
        var shell = Color.Parse(dark ? deep ? "#FF080B0F" : "#FF202226" : white ? "#FFE7EAEE" : "#FFE8E9EB");
        var panel = Color.Parse(dark ? deep ? "#FF1E232A" : "#FF303337" : white ? "#FFF9FAFC" : "#FFF6F7F8");
        var raised = Color.Parse(dark ? deep ? "#FF2B323B" : "#FF45484D" : white ? "#FFFFFFFF" : "#FFD8DADD");
        return FinishPreset(palette with
        {
            TideBase = shell,
            TideColour = Color.Parse(dark ? deep ? "#FF030507" : "#FF17191C" : white ? "#FFCCD2D9" : "#FFCCCFD4"),
            Panel = panel, Panel2 = raised,
            Panel3 = Color.Parse(dark ? deep ? "#FF37414D" : "#FF50545B" : white ? "#FFD9DEE5" : "#FFC9CDD2"),
            PanelHover = Blend(raised, dark ? Colors.White : Colors.Black, .08),
            Text = Color.Parse(dark ? "#FFF5F7FA" : "#FF171C23"),
            TextSoft = Color.Parse(dark ? "#FFD9E0E8" : "#FF343E4A"),
            Muted = Color.Parse(dark ? "#FFBDC8D5" : "#FF424F5E"),
            Muted2 = Color.Parse(dark ? "#FFAFBDCC" : "#FF4B5969"),
            Line = Color.Parse(dark ? "#FF696D74" : "#FFA7ADB5"),
            LineStrong = Color.Parse(dark ? "#FFA5A8AF" : "#FF607184"),
            Button = raised,
            ButtonHover = Blend(raised, dark ? Colors.White : Colors.Black, .10),
            ButtonPressed = Blend(raised, Colors.Black, dark ? .16 : .12),
            AccentSoft = Blend(panel, palette.Accent, dark ? .20 : .12)
        });
    }

    private static CuiPalette Western(CuiPalette palette, CuiAppearance appearance)
    {
        var dark = appearance is CuiAppearance.Dark or CuiAppearance.SuperDark;
        var deep = appearance == CuiAppearance.SuperDark;
        var white = appearance == CuiAppearance.SuperBright;
        // Atlas V8 Western (Leather & Copper) tokens: dark bg #231c16 / panel #30261d /
        // panel2 #45372a / inset #19140f / border #7c654a; light (V8 CSS) bg #f2e7d3 /
        // panel #fcf5e6 / panel2 #e6d6b8 / inset #ddccab / border #b29b74.
        var shell = Color.Parse(dark ? deep ? "#FF160F09" : "#FF231C16" : white ? "#FFF8EFD9" : "#FFF2E7D3");
        var panel = Color.Parse(dark ? deep ? "#FF2E2116" : "#FF30261D" : white ? "#FFFFF7E5" : "#FFFCF5E6");
        var raised = Color.Parse(dark ? deep ? "#FF3B2B1C" : "#FF45372A" : white ? "#FFFFFBF0" : "#FFE6D6B8");
        return FinishPreset(palette with
        {
            TideBase = shell,
            TideColour = Color.Parse(dark ? deep ? "#FF0E0905" : "#FF19140F" : white ? "#FFEEDDAD" : "#FFDDCCAB"),
            Panel = panel, Panel2 = raised,
            Panel3 = Color.Parse(dark ? "#FF4E3E2E" : "#FFE0CCA4"),
            PanelHover = Blend(raised, Color.Parse("#FFC29558"), .15),
            Text = Color.Parse(dark ? "#FFF3E7D0" : "#FF35291B"),
            TextSoft = Color.Parse(dark ? "#FFEBD2AA" : "#FF523A20"),
            Muted = Color.Parse(dark ? "#FFC9B89C" : "#FF6B5841"),
            Muted2 = Color.Parse(dark ? "#FFD5B88E" : "#FF6D502E"),
            Line = Color.Parse(dark ? "#FF7C654A" : "#FFB29B74"),
            LineStrong = Color.Parse(dark ? "#FFD5AA70" : "#FF80613C"),
            Button = Color.Parse(dark ? "#FF45372A" : "#FFE6D6B8"),
            ButtonHover = Color.Parse(dark ? "#FF553F2C" : "#FFEFDFC2"),
            ButtonPressed = Color.Parse(dark ? "#FF33261B" : "#FFD9C098"),
            AccentSoft = Blend(panel, palette.Accent, dark ? .18 : .12)
        });
    }

    private static CuiPalette FinishPreset(CuiPalette palette) => palette with
    {
        // Preserve every app/override accent anchor; make focus and ink readable
        // against the preset's own surfaces rather than changing that identity.
        Focus = CuiContrast.EnsureForegroundContrast(palette.Accent, Blend(palette.TideBase, palette.Panel, palette.Panel.A / 255d), 3),
        AccentInk = CuiContrast.Ratio(Colors.Black, palette.Accent) >= CuiContrast.Ratio(Colors.White, palette.Accent) ? Colors.Black : Colors.White,
        AccentBorder = palette.Accent
    };

    private static CuiSurfaceHue Hue(string tide, string accent, string secondary, string strong, string soft) =>
        new(tide, accent, secondary, strong, soft);

    private static Color WithAlpha(Color value, byte alpha) =>
        Color.FromArgb(alpha, value.R, value.G, value.B);

    private static Color Blend(Color first, Color second, double secondWeight)
    {
        var weight = Math.Clamp(secondWeight, 0, 1);
        return Color.FromArgb(
            255,
            (byte)Math.Round(first.R + (second.R - first.R) * weight),
            (byte)Math.Round(first.G + (second.G - first.G) * weight),
            (byte)Math.Round(first.B + (second.B - first.B) * weight));
    }
}
