using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using CakeOS.Cui.Themes;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

/// <summary>
/// Atlas v5.2 owner density roles. The editable Atlas installs one
/// selector-scoped weight patch after every earlier construction normaliser:
/// page and section titles 900, section labels 750, commands and navigation
/// 700, selected navigation 800, field labels 700 and dialog headings 850.
/// The Atlas-matched appearance is Professional; the other presets and high
/// contrast keep their existing typography.
/// </summary>
public sealed class CuiAtlasDensityRoleTests
{
    [Fact]
    public void Atlas_role_weights_publish_for_every_appearance()
    {
        var resources = new ResourceDictionary();
        CuiThemeResourceApplier.ApplyToResources(resources,
            CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Professional), new());
        Assert.Equal((FontWeight)CuiAtlasDensityRoles.PageTitleWeight, resources["CuiPageTitleFontWeight"]);
        Assert.Equal((FontWeight)900, resources["CuiSectionTitleFontWeight"]);
        Assert.Equal((FontWeight)750, resources["CuiSectionLabelFontWeight"]);
        Assert.Equal((FontWeight)700, resources["CuiNavigationFontWeight"]);
        Assert.Equal((FontWeight)800, resources["CuiSelectedNavigationFontWeight"]);
        Assert.Equal((FontWeight)700, resources["CuiFieldLabelFontWeight"]);
        Assert.Equal((FontWeight)850, resources["CuiDialogTitleFontWeight"]);

        // The roles are surface semantics, so every appearance carries the same
        // weights; high contrast changes contrast, not these role weights.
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
            var (root, diagnostics) = loader.LoadMarkup("<Page><Container Type='Vertical Stack'>" +
                "<Text Text='Page' FontRole='PageTitle'/>" +
                "<Text Text='Section' FontRole='SectionTitle'/>" +
                "<Text Text='Label' FontRole='SectionLabel'/>" +
                "<Text Text='Nav' FontRole='Navigation'/>" +
                "<Text Text='Selected' FontRole='SelectedNavigation'/>" +
                "<Text Text='Field' FontRole='FieldLabel'/>" +
                "<Text Text='Dialog' FontRole='DialogHeading'/>" +
                "<Text Text='Own' FontRole='PageTitle' FontWeight='800'/>" +
                "<Text Text='Main'/>" +
                "</Container></Page>");
            Assert.Empty(diagnostics); Assert.NotNull(root);
            var window = new Window { Content = root, Resources = resources, Width = 480, Height = 480 };
            try
            {
                window.Show(); window.UpdateLayout();
                var text = root!.GetVisualDescendants().OfType<TextBlock>()
                    .ToDictionary(block => block.Text!, block => block);
                Assert.Equal((FontWeight)900, text["Page"].FontWeight);
                Assert.Equal((FontWeight)900, text["Section"].FontWeight);
                Assert.Equal((FontWeight)750, text["Label"].FontWeight);
                Assert.Equal((FontWeight)700, text["Nav"].FontWeight);
                Assert.Equal((FontWeight)800, text["Selected"].FontWeight);
                Assert.Equal((FontWeight)700, text["Field"].FontWeight);
                Assert.Equal((FontWeight)850, text["Dialog"].FontWeight);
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
            var (root, diagnostics) = loader.LoadMarkup("<Page><Container Type='Vertical Stack'>" +
                "<Text Text='Row' FontRole='{Binding RowRole}'/>" +
                "</Container></Page>");
            Assert.Empty(diagnostics); Assert.NotNull(root); loader.WireBindings(root!);
            var window = new Window { Content = root, Resources = resources, Width = 480, Height = 480 };
            try
            {
                window.Show(); window.UpdateLayout();
                var row = root!.GetVisualDescendants().OfType<TextBlock>().Single();
                Assert.Equal((FontWeight)700, row.FontWeight);
                model.Set("RowRole", "SelectedNavigation");
                loader.RefreshBindings(); window.UpdateLayout();
                Assert.Equal((FontWeight)800, row.FontWeight);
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
            var (root, diagnostics) = loader.LoadMarkup("<Page><Container Type='Vertical Stack'>" +
                "<Text Text='Page' FontRole='PageTitle'/>" +
                "<Text Text='Label' FontRole='SectionLabel'/>" +
                "</Container></Page>");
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
