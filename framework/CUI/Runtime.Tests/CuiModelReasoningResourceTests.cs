using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using CakeOS.Cui.Themes;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

public sealed class CuiModelReasoningResourceTests
{
    private static readonly (string Level, string Role)[] Roles =
    [
        ("Low", "Tertiary"),
        ("Balanced", "Secondary"),
        ("High", "Primary"),
        ("Max", "PrimaryPressed")
    ];

    [Fact]
    public async Task Primitive_bootstrap_and_global_theme_changes_publish_all_consumed_reasoning_brushes()
    {
        // This existing host calls CuiNativeHost.InitialisePrimitiveTheme, the
        // same primitive-only bootstrap as Desktop.App; it loads no legacy AXAML.
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var app = Assert.IsAssignableFrom<Application>(Application.Current);
            object? Resource(string key) => app.TryFindResource(key, out var value) ? value : null;
            AssertRoles(Resource);

            CuiThemeResourceApplier.Apply(CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Bright, CuiTheme.Professional));
            AssertRoles(Resource);
            var professional = CaptureFills(Resource);
            CuiThemeResourceApplier.Apply(CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Glow));
            AssertRoles(Resource);
            var glow = CaptureFills(Resource);
            foreach (var (level, _) in Roles)
                Assert.NotEqual(professional[level], glow[level]);

            CuiThemeResourceApplier.Apply(CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Glow),
                customTheme: CuiCustomThemeContract.CreateDefault());
            AssertRoles(Resource);
            foreach (var (level, _) in Roles)
                Assert.IsAssignableFrom<ISolidColorBrush>(Resource($"HavenModelReasoning{level}Brush"));
        }, CancellationToken.None);
    }

    [Fact]
    public void Reused_scoped_resources_publish_reasoning_roles_for_every_preset_and_appearance()
    {
        var resources = new ResourceDictionary();
        foreach (var theme in Enum.GetValues<CuiTheme>())
        foreach (var appearance in Enum.GetValues<CuiAppearance>())
        {
            CuiThemeResourceApplier.ApplyToResources(resources, CuiSurfacePaletteCatalog.For("Home", appearance, theme));
            AssertRoles(key => resources[key]);
        }

        CuiThemeResourceApplier.ApplyToResources(resources,
            CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Glow, "#405BD2"));
        var before = CaptureFills(key => resources[key]);
        CuiThemeResourceApplier.ApplyToResources(resources,
            CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Glow, "#E78D32"));
        var after = CaptureFills(key => resources[key]);
        foreach (var (level, _) in Roles)
            Assert.NotEqual(before[level], after[level]);
    }

    [Fact]
    public void Custom_and_high_contrast_reapplication_refresh_matching_reasoning_fill_and_ink()
    {
        var resources = new ResourceDictionary();
        var palette = CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Professional);
        var custom = CuiCustomThemeContract.CreateDefault();
        CuiThemeResourceApplier.ApplyToResources(resources, palette);
        var preset = CaptureFills(key => resources[key]);
        CuiCustomThemeResourceApplier.ApplyToResources(resources, custom);
        AssertRoles(key => resources[key]);
        var authored = CaptureFills(key => resources[key]);
        foreach (var (level, _) in Roles)
            Assert.NotEqual(preset[level], authored[level]);

        var highContrast = new CuiAccessibilitySettings { HighContrast = true };
        CuiThemeResourceApplier.ApplyToResources(resources, palette, highContrast);
        CuiCustomThemeResourceApplier.ApplyToResources(resources, custom, highContrast);
        AssertRoles(key => resources[key]);
        foreach (var (level, _) in Roles)
        {
            var background = Assert.IsAssignableFrom<ISolidColorBrush>(resources[$"HavenModelReasoning{level}Brush"]);
            var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(resources[$"HavenModelReasoning{level}ForegroundBrush"]);
            Assert.Equal(255, background.Color.A);
            Assert.True(CuiContrast.Ratio(background.Color, foreground.Color) >= 7,
                $"{level}: foreground={foreground.Color}, background={background.Color}.");
        }

        CuiThemeResourceApplier.ApplyToResources(resources, palette);
        CuiCustomThemeResourceApplier.ApplyToResources(resources, custom);
        AssertRoles(key => resources[key]);
        var restored = CaptureFills(key => resources[key]);
        foreach (var (level, _) in Roles)
            Assert.Equal(authored[level], restored[level]);
    }

    private static void AssertRoles(Func<string, object?> resource)
    {
        foreach (var (level, role) in Roles)
        {
            var fill = Assert.IsAssignableFrom<IBrush>(resource($"HavenModelReasoning{level}Brush"));
            var ink = Assert.IsAssignableFrom<IBrush>(resource($"HavenModelReasoning{level}ForegroundBrush"));
            Assert.Same(resource($"CuiAccent{role}Brush"), fill);
            Assert.Same(resource($"CuiAccent{role}ForegroundBrush"), ink);
        }
    }

    private static Dictionary<string, string> CaptureFills(Func<string, object?> resource) => Roles.ToDictionary(
        item => item.Level,
        item => resource($"HavenModelReasoning{item.Level}Brush") switch
        {
            ISolidColorBrush solid => solid.Color.ToString(),
            IGradientBrush gradient => string.Join('|', gradient.GradientStops.Select(stop => stop.Color.ToString())),
            _ => throw new InvalidOperationException("The preset/default custom fixture requires a solid or gradient fill.")
        });
}
