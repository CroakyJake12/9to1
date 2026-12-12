using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Themes;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

public sealed class CuiAtlasAppearanceFeedbackTests
{
    [Fact]
    public void Every_gallery_preview_and_retained_material_resolves_within_native_capabilities()
    {
        foreach (var theme in CuiThemeCatalog.All)
        foreach (var appearance in Enum.GetValues<CuiAppearance>())
        {
            var resources = new ResourceDictionary();
            var palette = CuiSurfacePaletteCatalog.For("Home", appearance, theme.Theme);
            CuiThemeResourceApplier.ApplyToResources(resources, palette);
            if (theme.Theme == CuiTheme.FrostedGlass)
            {
                var pane = Assert.IsType<CuiMaterialBrush>(resources["CuiSurfaceMaterial"]);
                var floating = Assert.IsType<CuiMaterialBrush>(resources["CuiFloatingSurfaceMaterial"]);
                Assert.Equal(CuiMaterialBrush.MaximumBlurRadius, pane.BlurRadius);
                Assert.Equal(CuiMaterialBrush.MaximumBlurRadius, floating.BlurRadius);
            }
        }
    }

    [Fact]
    public void Atlas_gallery_has_nine_choices_without_retiring_saved_materials()
    {
        // Specification V8 s2.C.a.ii.1 lists all nine built-ins in this order.
        Assert.Equal(new[] { "Professional", "Glow", "Playful", "Frosted Glass", "Bubble", "Metallic", "Retro", "Western", "Comic" },
            CuiThemeCatalog.Visible.Select(theme => theme.DisplayName));
        Assert.Equal(CuiTheme.Metallic, CuiThemeCatalog.Parse("Metallic"));
        Assert.Equal(CuiTheme.Western, CuiThemeCatalog.Parse("Western"));
        var dark = CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Professional);
        Assert.Equal(Color.Parse("#17181B"), dark.TideBase);
        Assert.Equal(Color.Parse("#212329"), dark.Panel);
        Assert.Equal(Color.Parse("#2B2E35"), dark.Panel2);
        var light = CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Bright, CuiTheme.Professional);
        Assert.Equal(Color.Parse("#F3F4F7"), light.TideBase);
        Assert.Equal(Colors.White, light.Panel);
        Assert.Equal(Color.Parse("#E7E9EE"), light.Panel2);
    }

    [Theory]
    [InlineData(CuiTheme.Playful)]
    [InlineData(CuiTheme.FrostedGlass)]
    public void Reference_material_hue_follows_the_selected_accent_in_both_modes(CuiTheme theme)
    {
        foreach (var mode in new[] { CuiAppearance.Bright, CuiAppearance.Dark })
        {
            var blue = CuiSurfacePaletteCatalog.For("Home", mode, theme, "#2455FF");
            var orange = CuiSurfacePaletteCatalog.For("Home", mode, theme, "#FF6847");
            Assert.NotEqual(blue.TideBase, orange.TideBase);
            Assert.NotEqual(blue.TideColour, orange.TideColour);
            // V6 Frosted Light's panel has 99.5% lightness and 48% alpha: distinct
            // accent hues can both round to #7AFEFEFE. Its painted hue comes from
            // the backing material, not a stronger tint invented for the pane.
            Assert.NotEqual(PaintedPanel(blue), PaintedPanel(orange));
            Assert.InRange(Math.Abs(blue.TideBase.ToHsl().L - orange.TideBase.ToHsl().L), 0, .01);
        }

        static Color PaintedPanel(CuiPalette palette)
        {
            var alpha = palette.Panel.A / 255d;
            byte Channel(byte canvas, byte pane) => (byte)Math.Round(canvas + (pane - canvas) * alpha);
            return Color.FromRgb(Channel(palette.TideBase.R, palette.Panel.R),
                Channel(palette.TideBase.G, palette.Panel.G), Channel(palette.TideBase.B, palette.Panel.B));
        }
    }

    [Fact]
    public void Bubble_dark_uses_the_final_material_table_without_capturing_the_action_accent()
    {
        var blue = CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Bubble, "#2455FF");
        var orange = CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, CuiTheme.Bubble, "#FF6847");
        Assert.Equal(Color.Parse("#2B1D35"), blue.TideBase);
        Assert.Equal(Color.Parse("#E84B344F"), blue.Panel);
        Assert.Equal(Color.Parse("#E8694C6C"), blue.Panel2);
        Assert.Equal(Color.Parse("#22172A"), blue.Panel3);
        Assert.Equal(blue.TideBase, orange.TideBase);
        Assert.Equal(blue.Panel, orange.Panel);
        Assert.NotEqual(blue.Accent, orange.Accent);
    }

    [Fact]
    public void Glow_display_levels_rebuild_the_same_field_without_changing_accent_ownership()
    {
        foreach (var mode in new[] { CuiAppearance.Bright, CuiAppearance.Dark })
        {
            var source = CuiSurfacePaletteCatalog.For("Home", mode, CuiTheme.Glow, "#405BD2");
            var dim = CuiAccessibilityPalette.Resolve(source, new() { Brightness = 0, ColourContrast = 20 });
            var bright = CuiAccessibilityPalette.Resolve(source, new() { Brightness = 100, ColourContrast = 80 });
            Assert.NotNull(source.GlowField);
            Assert.NotEqual(dim.GlowField, bright.GlowField);
            Assert.NotEqual(dim.Panel, bright.Panel);
            Assert.Equal(source.Accent, bright.Accent);
            Assert.Equal(source.AccentSecondary, dim.AccentSecondary);
        }
    }

    [Fact]
    public async Task Slider_rail_buttons_do_not_paint_partial_hover_bands_and_outline_hover_preserves_authored_border()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch<bool>(async () =>
        {
            using var loader = new CuiControlLoader();
            loader.SetSurface("Home"); loader.SetAppearance(CuiAppearance.Dark);
            var (root, diagnostics) = loader.LoadMarkup("""
                <Cui><Theme Name="Professional"><Container Type="Vertical Stack">
                  <Input id="level" Type="Slider" Width="240" Height="34" Minimum="0" Maximum="100" Value="50" />
                  <Button id="outline" Content="Outline" Width="240" Height="38" Background="#243040" BorderColor="#68A080" BorderWidth="2" HoverTint="Outline" />
                  <Button id="other" Content="Other" Width="240" Height="38" />
                </Container></Theme></Cui>
                """);
            Assert.Empty(diagnostics);
            loader.WireBindings(root!);
            var window = new Window { Content = root, Width = 320, Height = 220 };
            window.Show(); Pump();
            var rails = window.GetVisualDescendants().OfType<RepeatButton>().Where(button =>
                button.Name is "PART_DecreaseButton" or "PART_IncreaseButton").ToArray();
            Assert.Equal(2, rails.Length);
            foreach (var rail in rails)
            {
                Hover(window, rail);
                Assert.True(rail.IsPointerOver);
                Assert.Null(Assert.Single(rail.GetVisualDescendants().OfType<CuiMaterialBorder>()).HoverTint);
            }
            var outline = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == "outline");
            var frame = Assert.Single(outline.GetVisualDescendants().OfType<CuiMaterialBorder>());
            var originalWidth = frame.BorderThickness;
            var originalBrush = frame.BorderBrush;
            Hover(window, outline);
            Assert.Null(frame.HoverTint);
            Assert.NotNull(frame.HoverOutline);
            Assert.Equal(originalWidth, frame.BorderThickness);
            Assert.Same(originalBrush, frame.BorderBrush);
            var other = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == "other");
            Assert.Equal(new Thickness(0), other.BorderThickness);
            Hover(window, other);
            Assert.Null(frame.HoverOutline);
            Assert.Equal(originalWidth, frame.BorderThickness);
            Assert.Same(originalBrush, frame.BorderBrush);
            window.Close();
            await Task.CompletedTask;
            return true;
        }, CancellationToken.None);
    }

    private static void Hover(Window window, Control control)
    {
        window.UpdateLayout(); Pump();
        using (window.CaptureRenderedFrame()) { }
        window.MouseMove(control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value);
        Pump();
    }
    private static void Pump() => Dispatcher.UIThread.RunJobs();
}
