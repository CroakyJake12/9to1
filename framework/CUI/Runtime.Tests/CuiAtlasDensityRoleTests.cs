using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui.Themes;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

/// <summary>
/// Professional uses the current 9UI role weights. Other presets and
/// high contrast retain the shared role weights. An authored weight wins.
/// </summary>
public sealed class CuiAtlasDensityRoleTests
{
    [Fact]
    public void Atlas_role_weights_publish_for_every_appearance()
    {
        var resources = new ResourceDictionary();
        CuiThemeResourceApplier.ApplyToResources(resources,
            CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Professional), new());
        Assert.Equal(FontWeight.ExtraBold, resources["CuiPageTitleFontWeight"]);
        Assert.Equal(FontWeight.ExtraBold, resources["CuiSectionTitleFontWeight"]);
        Assert.Equal(FontWeight.Bold, resources["CuiSectionLabelFontWeight"]);
        Assert.Equal(FontWeight.SemiBold, resources["CuiNavigationFontWeight"]);
        Assert.Equal(FontWeight.Bold, resources["CuiSelectedNavigationFontWeight"]);
        Assert.Equal(FontWeight.SemiBold, resources["CuiFieldLabelFontWeight"]);
        Assert.Equal(FontWeight.ExtraBold, resources["CuiDialogTitleFontWeight"]);

        // All other appearances share the fallback role table.
        foreach (var (theme, highContrast) in new[]
                 {
                     (CuiTheme.Glow, false), (CuiTheme.Playful, false), (CuiTheme.Cinematic, false),
                     (CuiTheme.Professional, true)
                 })
        {
            CuiThemeResourceApplier.ApplyToResources(resources,
                CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, theme), new() { HighContrast = highContrast });
            foreach (var role in CuiAtlasDensityRoles.WeightedRoles)
                Assert.Equal((FontWeight)CuiAtlasDensityRoles.Weight(role),
                    resources[CuiAtlasDensityRoles.ResourceKey(role)]);
        }
    }

    [Fact]
    public async Task Atlas_roles_resolve_to_their_weight_and_authored_weight_still_wins()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var resources = new ResourceDictionary();
            CuiThemeResourceApplier.ApplyToResources(resources,
                CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Professional), new());
            using var loader = new CuiControlLoader();
            var (root, diagnostics) = loader.LoadMarkup("<Theme Name='Professional'><Page><Container Type='Vertical Stack'>" +
                "<Text Text='Page' FontRole='PageTitle'/>" +
                "<Text Text='Section' FontRole='SectionTitle'/>" +
                "<Text Text='Label' FontRole='SectionLabel'/>" +
                "<Text Text='Nav' FontRole='Navigation'/>" +
                "<Text Text='Selected' FontRole='SelectedNavigation'/>" +
                "<Text Text='Field' FontRole='FieldLabel'/>" +
                "<Text Text='Dialog' FontRole='DialogHeading'/>" +
                "<Text Text='Own' FontRole='PageTitle' FontWeight='800'/>" +
                "<Text Text='Main'/>" +
                "</Container></Page></Theme>");
            Assert.Empty(diagnostics); Assert.NotNull(root);
            var window = new Window { Content = root, Resources = resources, Width = 480, Height = 480 };
            try
            {
                window.Show(); window.UpdateLayout();
                var text = root!.GetVisualDescendants().OfType<TextBlock>()
                    .ToDictionary(block => block.Text!, block => block);
                Assert.Equal(FontWeight.ExtraBold, text["Page"].FontWeight);
                Assert.Equal(FontWeight.ExtraBold, text["Section"].FontWeight);
                Assert.Equal(FontWeight.Bold, text["Label"].FontWeight);
                Assert.Equal(FontWeight.SemiBold, text["Nav"].FontWeight);
                Assert.Equal(FontWeight.Bold, text["Selected"].FontWeight);
                Assert.Equal(FontWeight.SemiBold, text["Field"].FontWeight);
                Assert.Equal(FontWeight.ExtraBold, text["Dialog"].FontWeight);
                // A deliberate authored weight is an instance value, so the role
                // does not overwrite it; Main keeps the ordinary body typography.
                Assert.Equal((FontWeight)800, text["Own"].FontWeight);
                Assert.Equal(CuiTypography.BodyWeight, text["Main"].FontWeight);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Atlas_role_binding_updates_with_the_row_state()
    {
        // The shared Settings navigation binds FontRole per row, so the role has
        // to travel through the literal/binding projection, not only as markup.
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var resources = new ResourceDictionary();
            CuiThemeResourceApplier.ApplyToResources(resources,
                CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Professional), new());
            var model = new CuiViewModel();
            model.Set("RowRole", "Navigation");
            using var loader = new CuiControlLoader(); loader.SetBindingContext(model);
            var (root, diagnostics) = loader.LoadMarkup("<Theme Name='Professional'><Page><Container Type='Vertical Stack'>" +
                "<Text Text='Row' FontRole='{Binding RowRole}'/>" +
                "</Container></Page></Theme>");
            Assert.Empty(diagnostics); Assert.NotNull(root); loader.WireBindings(root!);
            var window = new Window { Content = root, Resources = resources, Width = 480, Height = 480 };
            try
            {
                window.Show(); window.UpdateLayout();
                var row = root!.GetVisualDescendants().OfType<TextBlock>().Single();
                Assert.Equal(FontWeight.SemiBold, row.FontWeight);
                model.Set("RowRole", "SelectedNavigation");
                loader.RefreshBindings(); window.UpdateLayout();
                Assert.Equal(FontWeight.Bold, row.FontWeight);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Atlas_roles_keep_custom_theme_heading_and_body_typography()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var defaults = CuiCustomThemeContract.CreateDefault();
            var theme = defaults with
            {
                Fonts = defaults.Fonts with
                {
                    Heading = new("Inter", 600, 31), Body = new("Inter", 500, 15)
                }
            };
            using var loader = new CuiControlLoader();
            var (root, diagnostics) = loader.LoadMarkup("<Theme Name='Professional'><Page><Container Type='Vertical Stack'>" +
                "<Text Text='Page' FontRole='PageTitle'/>" +
                "<Text Text='Label' FontRole='SectionLabel'/>" +
                "</Container></Page></Theme>");
            Assert.Empty(diagnostics); Assert.NotNull(root);
            foreach (var control in root!.GetVisualDescendants().Prepend(root).OfType<Control>())
                CuiCustomThemeResourceApplier.ApplyToResources(control.Resources, theme);
            var window = new Window { Content = root, Width = 480, Height = 480 };
            try
            {
                window.Show(); window.UpdateLayout();
                var text = root.GetVisualDescendants().OfType<TextBlock>()
                    .ToDictionary(block => block.Text!, block => block);
                Assert.Equal(31, text["Page"].FontSize);
                Assert.Equal((FontWeight)600, text["Page"].FontWeight);
                Assert.Equal(15, text["Label"].FontSize);
                Assert.Equal((FontWeight)500, text["Label"].FontWeight);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }
}
