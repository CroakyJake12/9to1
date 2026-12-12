using CakeOS.Cui.Themes;
using Haven.Core;

namespace Haven.Desktop.HavenUI.Tokens;

/// <summary>
/// The visual personality of one canonical Haven theme: how the shared
/// component system expresses radius, borders, shadows, motion and interaction
/// feedback on top of a resolved surface palette. Layout, spacing rhythm,
/// navigation and control identity are intentionally absent — themes never
/// change information architecture.
/// </summary>
internal sealed record HavenThemeExpression(
    HavenUiTheme Theme,
    string DisplayName,
    string Description,
    double ControlRadiusScale,
    double CardRadiusScale,
    double PopupRadiusScale,
    double MotionDurationScale,
    double ShadowOpacityScale,
    double BorderIntensity)
{
    /// <summary>Baseline radii matching the pre-theme Haven geometry.</summary>
    internal const double BaseControlRadius = 10d;
    internal const double BaseCardRadius = 16d;
    internal const double BasePopupRadius = 20d;
}

/// <summary>
/// Compatibility facade over the canonical <see cref="CuiThemeCatalog"/>.
/// Only the five themes that predate the canonical nine have a legacy
/// <see cref="HavenUiTheme"/> identity; their geometry, descriptions and
/// motion are projected from the canonical definitions (single authority).
/// Glow remains this facade's fallback/identity transform so legacy callers
/// (which map canonical-only themes to Glow) keep their existing behaviour.
/// </summary>
internal static class HavenThemeCatalog
{
    internal static IReadOnlyList<HavenThemeExpression> All { get; } =
        CuiThemeCatalog.All
            .Where(expression => Enum.IsDefined<HavenUiTheme>((HavenUiTheme)(int)expression.Theme))
            .Select(expression => new HavenThemeExpression(
                (HavenUiTheme)(int)expression.Theme,
                expression.DisplayName,
                expression.Description,
                expression.ControlRadiusScale,
                expression.CardRadiusScale,
                expression.PopupRadiusScale,
                expression.MotionDurationScale,
                expression.ShadowOpacityScale,
                expression.BorderIntensity))
            .ToArray();

    /// <summary>
    /// Resolves a theme expression; unknown values fall back to Glow so a
    /// malformed preference can never prevent Haven from launching.
    /// </summary>
    internal static HavenThemeExpression Resolve(HavenUiTheme theme)
    {
        foreach (var candidate in All)
            if (candidate.Theme == theme)
                return candidate;
        return All[0];
    }

    /// <summary>
    /// Parses a persisted theme name through the canonical catalog, falling
    /// back to Glow. Canonical-only themes (Professional, Frosted Glass,
    /// Metallic, Western) have no legacy identity and also resolve to Glow,
    /// matching <c>UserPreferencesService.LegacyThemeFor</c>.
    /// </summary>
    internal static HavenUiTheme Parse(string? value) => CuiThemeCatalog.Parse(value) switch
    {
        CuiTheme.Bubble => HavenUiTheme.Bubble,
        CuiTheme.Retro => HavenUiTheme.Retro,
        CuiTheme.Playful => HavenUiTheme.Playful,
        CuiTheme.Cinematic => HavenUiTheme.Cinematic,
        _ => HavenUiTheme.Glow
    };

    /// <summary>Returns the canonical persisted name for a theme.</summary>
    internal static string Name(HavenUiTheme theme) =>
        All.FirstOrDefault(expression => expression.Theme == theme)?.DisplayName ?? All[0].DisplayName;
}
