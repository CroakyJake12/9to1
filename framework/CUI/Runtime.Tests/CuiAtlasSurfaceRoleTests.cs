using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui.Themes;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

public sealed class CuiAtlasSurfaceRoleTests
{
    [Fact]
    public void Professional_dark_binds_search_to_the_panel_and_navigation_to_readable_selection_ink()
    {
        var resources = RoleResources(CuiAppearance.Dark, CuiTheme.Professional);
        Assert.Same(resources["CuiPanelBrush"], resources["CuiSearchSurfaceBrush"]);
        Assert.Same(resources["CuiAccentSecondaryBrush"], resources["CuiNavigationSelectionBrush"]);
        Assert.Same(resources["CuiAccentSecondaryForegroundBrush"], resources["CuiNavigationSelectionForegroundBrush"]);
        Assert.NotEqual(Colour(resources, "CuiSelectionBrush"), Colour(resources, "CuiNavigationSelectionBrush"));
        Assert.NotEqual(Colour(resources, "CuiSearchSurfaceBrush"), Colour(resources, "CuiNavigationSelectionBrush"));
        Assert.True(CuiContrast.Ratio(Colour(resources, "CuiNavigationSelectionForegroundBrush"),
            Colour(resources, "CuiNavigationSelectionBrush")) >= 4.5);
    }

    [Fact]
    public void Other_themes_or_accessibility_settings_keep_the_original_roles_and_explicit_accent_keeps_its_selection()
    {
        var otherCases = new[]
        {
            RoleResources(CuiAppearance.Dark, CuiTheme.Glow),
            RoleResources(CuiAppearance.Bright, CuiTheme.Professional),
            RoleResources(CuiAppearance.SuperDark, CuiTheme.Professional),
            RoleResources(CuiAppearance.Dark, CuiTheme.Professional, new() { HighContrast = true }),
            RoleResources(CuiAppearance.Dark, CuiTheme.Professional, new() { Brightness = 70 }),
            RoleResources(CuiAppearance.Dark, CuiTheme.Professional, new() { ColourContrast = 70 }),
        };
        foreach (var resources in otherCases)
        {
            Assert.Same(resources["CuiPanelBrush"], resources["CuiSearchSurfaceBrush"]);
            var role = resources["CuiTheme"] is CuiTheme.Professional && resources["CuiHighContrast"] is false
                ? "CuiAccentSecondary" : "CuiSelection";
            Assert.Same(resources[role + "Brush"], resources["CuiNavigationSelectionBrush"]);
            Assert.Same(resources[role + "ForegroundBrush"], resources["CuiNavigationSelectionForegroundBrush"]);
        }
        var explicitlyAccented = RoleResources(CuiAppearance.Dark, CuiTheme.Professional, accent: "#D146E6");
        Assert.Same(explicitlyAccented["CuiPanelBrush"], explicitlyAccented["CuiSearchSurfaceBrush"]);
        Assert.NotEqual(Colour(RoleResources(CuiAppearance.Dark, CuiTheme.Professional), "CuiNavigationSelectionBrush"),
            Colour(explicitlyAccented, "CuiNavigationSelectionBrush"));
        Assert.Same(explicitlyAccented["CuiAccentSecondaryBrush"], explicitlyAccented["CuiNavigationSelectionBrush"]);
        Assert.Same(explicitlyAccented["CuiAccentSecondaryForegroundBrush"], explicitlyAccented["CuiNavigationSelectionForegroundBrush"]);

        var custom = RoleResources(CuiAppearance.Dark, CuiTheme.Professional);
        CuiCustomThemeResourceApplier.ApplyToResources(custom, CuiCustomThemeContract.CreateDefault("Testing"));
        Assert.Same(custom["CuiPanelBrush"], custom["CuiSearchSurfaceBrush"]);
        Assert.Same(custom["CuiSelectionBrush"], custom["CuiNavigationSelectionBrush"]);
        Assert.Same(custom["CuiSelectionForegroundBrush"], custom["CuiNavigationSelectionForegroundBrush"]);
    }

    [Fact]
    public async Task Explicit_navigation_role_paints_only_when_selected_and_other_controls_keep_their_roles()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var resources = RoleResources(CuiAppearance.Dark, CuiTheme.Professional);
            // The loader publishes its own resource provider on each authored control.
            // Supplying a Dark resource dictionary on the Window alone does not set
            // that provider's appearance: an unspecified context boots SuperDark.
            // Match the production path and prove the observed scoped token before
            // asserting the resulting native interactive paint.
            using var theme = new CuiThemePreferenceContext(new ProfessionalDarkPreference());
            using var loader = new CuiControlLoader();
            loader.SetSurface("Dev", "app.dev");
            loader.SetThemePreferenceContext(theme);
            var (root, diagnostics) = loader.LoadMarkup("""
                <Page><Container Type="Vertical Stack">
                  <Button id="nav" Content="Projects" SelectionRole="Navigation" Selected="true" Background="{Resource CuiTransparentBrush}" />
                  <Button id="ordinary" Content="Item" Selected="true" />
                  <Button id="primary" Content="Primary" Selected="true" AccentRole="Primary" />
                </Container></Page>
                """);
            Assert.Empty(diagnostics);
            Assert.NotNull(root);
            var window = new Window { Content = root, Width = 480, Height = 320 };
            try
            {
                window.Show();
                window.UpdateLayout();
                var buttons = root!.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.Name is not null)
                    .ToDictionary(button => button.Name!);
                Assert.True(buttons["nav"].Resources.TryGetResource("CuiNavigationSelectionBrush", null, out var navigationFill));
                Assert.Equal(Colour(resources, "CuiNavigationSelectionBrush"), Assert.IsAssignableFrom<ISolidColorBrush>(navigationFill).Color);
                Assert.Equal(CuiSelectionRole.Navigation, CuiPropertyPresentation.For(buttons["nav"]).Resolve("SelectionRole").Value);
                Assert.Equal(Colour(resources, "CuiNavigationSelectionBrush"), Assert.IsAssignableFrom<ISolidColorBrush>(buttons["nav"].Background).Color);
                Assert.Equal(Colour(resources, "CuiNavigationSelectionForegroundBrush"),
                    Assert.IsAssignableFrom<ISolidColorBrush>(buttons["nav"].Foreground).Color);
                Assert.Equal(Colour(resources, "CuiSelectionBrush"),
                    Assert.IsAssignableFrom<ISolidColorBrush>(buttons["ordinary"].Background).Color);
                Assert.Equal(Colour(resources, "CuiAccentPrimaryBrush"),
                    Assert.IsAssignableFrom<ISolidColorBrush>(buttons["primary"].Background).Color);

                CuiPropertyPresentation.SetSelected(buttons["nav"], false, "CUI authored Instance");
                Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(buttons["nav"].Background).Color);
                CuiPropertyPresentation.SetSelected(buttons["nav"], true, "CUI authored Instance");
                Assert.Equal(Colour(resources, "CuiNavigationSelectionBrush"), Assert.IsAssignableFrom<ISolidColorBrush>(buttons["nav"].Background).Color);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    private sealed class ProfessionalDarkPreference : ICuiThemePreferenceSource
    {
        public CuiThemePreferenceSnapshot Current { get; } = new("Professional", 1, "account:atlas-role-test", false,
            CuiAccessibilitySettings.Default, CuiAppearance.Dark);
        public event EventHandler? Changed { add { } remove { } }
    }

    private static ResourceDictionary RoleResources(CuiAppearance appearance, CuiTheme theme,
        CuiAccessibilitySettings? accessibility = null, string? accent = null)
    {
        var resources = new ResourceDictionary();
        CuiThemeResourceApplier.ApplyToResources(resources,
            CuiSurfacePaletteCatalog.For("Home", appearance, theme, accent, "app.home"), accessibility);
        return resources;
    }

    private static Color Colour(ResourceDictionary resources, string key) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(resources[key]).Color;
}
