using Avalonia.Headless;
using Avalonia.Media;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.HavenUI.Tokens;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class LegacyFontPreferencePublicationTests
{
    [Fact]
    public Task Saved_legacy_font_reaches_CUI_and_reload_without_resetting_other_accessibility() => InApplication(() =>
    {
        using var paths = new TemporaryPaths();
        var existing = new CuiAccessibilitySettings
        {
            Brightness = 63, ColourContrast = 72, DisplayScale = 1.25,
            HighContrast = true, ReduceMotion = true, CodeFontFamilyOverride = "DejaVu Sans Mono"
        };
        CuiThemeResourceApplier.Apply(CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Professional, null),
            existing, appearanceOverride: CuiAppearance.Dark);
        var preferences = new UserPreferencesService(paths);
        preferences.ApplyThemeChoice("Retro");
        preferences.SetFontPreference("DejaVu Sans");
        var expected = existing with { InterfaceFontFamilyOverride = "DejaVu Sans" };
        AssertPublished(expected, CuiTypography.ResolveInterfaceFontFamily("DejaVu Sans"));

        var reloaded = new UserPreferencesService(paths);
        Assert.Equal("DejaVu Sans", reloaded.FontPreference);
        Assert.Equal(CuiTheme.Retro, CuiSurfacePaletteCatalog.ActiveTheme);
        AssertPublished(expected, CuiTypography.ResolveInterfaceFontFamily("DejaVu Sans"));

        reloaded.SetFontPreference(null);
        Assert.Null(reloaded.FontPreference);
        // The retained high-contrast choice still wins over Retro's preset font.
        AssertPublished(existing, CuiTypography.InterfaceFontFamily);
        var normalContrast = existing with { HighContrast = false };
        CuiThemeResourceApplier.Apply(CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Retro, null),
            normalContrast, appearanceOverride: CuiAppearance.Dark);
        reloaded.SetFontPreference(null);
        AssertPublished(normalContrast, CuiTypography.RetroInterfaceFontFamily);
    });

    [Fact]
    public Task Home_snapshot_keeps_its_font_and_accessibility_authority_over_legacy_writes() => InApplication(() =>
    {
        using var paths = new TemporaryPaths();
        var preferences = new UserPreferencesService(paths);
        var theme = new CuiThemeDefinitionCatalog().Resolve("Retro");
        foreach (var homeFont in new string?[] { "DejaVu Sans Mono", null })
        {
            var home = new CuiAccessibilitySettings
            {
                Brightness = 37, ColourContrast = 58, DisplayScale = 1.4,
                ReduceMotion = true, InterfaceFontFamilyOverride = homeFont,
                CodeFontFamilyOverride = "DejaVu Sans Mono"
            };
            preferences.ApplyHomeThemePresentation(new CuiThemeResolution(theme, "Retro", null, false,
                home, ScopeId: "device:font-publication-test", Appearance: CuiAppearance.Dark));
            preferences.SetFontPreference("DejaVu Sans");
            Assert.Equal("DejaVu Sans", preferences.FontPreference);
            AssertPublished(home, homeFont is null ? CuiTypography.RetroInterfaceFontFamily
                : CuiTypography.ResolveInterfaceFontFamily(homeFont));
        }
    });

    private static void AssertPublished(CuiAccessibilitySettings expected, string family)
    {
        Assert.Equal(expected, CuiThemeResourceApplier.PublishedAccessibility);
        var resources = global::Avalonia.Application.Current!.Resources;
        Assert.Equal(new FontFamily(family), Assert.IsType<FontFamily>(resources["CuiInterfaceFontFamily"]));
        Assert.Equal(family, resources["CuiFontFamilyInterface"]);
        Assert.Equal(CuiTypography.ResolveCodeFontFamily(expected.CodeFontFamilyOverride), resources["CuiFontFamilyCode"]);
    }

    private static async Task InApplication(Action assertion)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(HavenSceneThemeFontTestApplication));
        await session.Dispatch(() =>
        {
            var activeTheme = CuiSurfacePaletteCatalog.ActiveTheme;
            var overrideAccent = CuiSurfacePaletteCatalog.OverrideAccent;
            var accent = CuiSurfacePaletteCatalog.AccentOverride;
            var legacyTheme = HavenPersonalisation.Theme;
            var legacyOverride = HavenPersonalisation.OverrideAccent;
            var legacyAccent = HavenPersonalisation.Accent;
            var legacyFont = HavenPersonalisation.FontFamilyName;
            var userFont = HavenUiFont.UserFamily;
            var userAvatar = HavenPersonalisation.UserAvatarEnabled;
            var havenAvatar = HavenPersonalisation.HavenAvatarEnabled;
            try { assertion(); }
            finally
            {
                HavenPersonalisation.Theme = legacyTheme;
                HavenPersonalisation.OverrideAccent = legacyOverride;
                HavenPersonalisation.Accent = legacyAccent;
                HavenPersonalisation.FontFamilyName = legacyFont;
                HavenPersonalisation.UserAvatarEnabled = userAvatar;
                HavenPersonalisation.HavenAvatarEnabled = havenAvatar;
                HavenUiFont.SetUserFamily(userFont);
                CuiSurfacePaletteCatalog.ActiveTheme = activeTheme;
                CuiSurfacePaletteCatalog.OverrideAccent = overrideAccent;
                CuiSurfacePaletteCatalog.AccentOverride = accent;
            }
        }, CancellationToken.None);
    }

    private sealed class TemporaryPaths : IAppPaths, IDisposable
    {
        public TemporaryPaths()
        {
            DataDirectory = Path.Combine(Path.GetTempPath(), "haven-font-publication-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataDirectory);
        }

        public string DataDirectory { get; }
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");

        public void Dispose()
        {
            try { Directory.Delete(DataDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
