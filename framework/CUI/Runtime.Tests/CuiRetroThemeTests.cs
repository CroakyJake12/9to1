using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Themes;
using CakeOS.Cui.Themes.Fonts;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

public sealed class CuiRetroThemeTests
{
    [Theory]
    [InlineData(CuiAppearance.Dark, "#16171A", "#1D1E22", "#26272C", "#ECECF0", "#A6A8B1")]
    [InlineData(CuiAppearance.Bright, "#F7F8FA", "#EFF0F3", "#E6E8EC", "#202127", "#565966")]
    public void Retro_uses_the_V10_neutral_editor_surfaces_in_both_appearance_modes(
        CuiAppearance appearance, string canvas, string panel, string raised, string text, string muted)
    {
        var palette = CuiSurfacePaletteCatalog.For("Home", appearance, CuiTheme.Retro, null);
        Assert.Equal(Color.Parse(canvas), palette.TideBase);
        Assert.Equal(Color.Parse(panel), palette.Panel);
        Assert.Equal(Color.Parse(raised), palette.Panel2);
        Assert.Equal(Color.Parse(text), palette.Text);
        Assert.Equal(Color.Parse(muted), palette.Muted);
    }

    [Fact]
    public void Retro_keeps_material_identity_and_readable_controls_with_independent_app_accents()
    {
        Assert.Equal(4, Enum.GetValues<CuiAppearance>().Select(appearance =>
            CuiSurfacePaletteCatalog.For("Home", appearance, CuiTheme.Retro, null).TideBase).Distinct().Count());
        foreach (var appearance in Enum.GetValues<CuiAppearance>())
        foreach (var app in new[] { "Home", "Boards", "Present" })
        foreach (var accent in new string?[] { null, "#FFFFFF", "#000000", "#168B4F", "#E0529A" })
        {
            var palette = CuiSurfacePaletteCatalog.For(app, appearance, CuiTheme.Retro, accent);
            var original = CuiSurfacePaletteCatalog.For("Home", appearance, CuiTheme.Retro, null);
            // Bubble retains the same original non-Glow action anchors. Glow
            // has its own approved default-app accent catalogue, so it is not
            // the baseline for Retro when no explicit override is supplied.
            var accentSource = CuiSurfacePaletteCatalog.For(app, appearance, CuiTheme.Bubble, accent);
            Assert.Equal(accentSource.Accent, palette.Accent);
            Assert.Equal(accentSource.AccentSecondary, palette.AccentSecondary);
            Assert.Equal(accentSource.AccentStrong, palette.AccentStrong);
            Assert.Equal(original.TideBase, palette.TideBase);
            Assert.Equal(original.Panel, palette.Panel);
            Assert.Equal(original.Panel2, palette.Panel2);
            Assert.Equal(original.Text, palette.Text);
            foreach (var surface in new[] { palette.TideBase, palette.TideColour, palette.Panel, palette.Panel2, palette.Panel3, palette.PanelHover })
            {
                Contrast(palette.Text, surface, 7, $"{appearance}/{app}/{accent} reading text");
                Contrast(palette.Muted, surface, 4.5, $"{appearance}/{app}/{accent} supporting text");
            }
            Contrast(palette.Focus, palette.Panel, 3, $"{appearance}/{app}/{accent} focus");
            var resources = new ResourceDictionary();
            CuiThemeResourceApplier.ApplyToResources(resources, palette);
            foreach (var state in new[] { "", "Hover", "Pressed" })
            {
                var foreground = Colour(resources, $"CuiButton{state}ForegroundBrush");
                var background = Colour(resources, $"CuiButton{state}Brush");
                Contrast(foreground, background, 4.5, $"{appearance}/{app}/{accent}/{state} button");
            }
        }
    }

    [Fact]
    public void High_contrast_and_display_adjustments_remain_reversible_and_separate_from_the_preset()
    {
        foreach (var appearance in new[] { CuiAppearance.Dark, CuiAppearance.Bright })
        {
            var palette = CuiSurfacePaletteCatalog.For("Present", appearance, CuiTheme.Retro, "#168B4F");
            var settings = new CuiAccessibilitySettings { Brightness = 75, ColourContrast = 25, ReduceMotion = true };
            var resources = new ResourceDictionary();
            CuiThemeResourceApplier.ApplyToResources(resources, palette, settings);
            var retainedBackground = Colour(resources, "CuiBackgroundBrush");
            var retainedFont = Assert.IsType<FontFamily>(resources["CuiInterfaceFontFamily"]);
            Assert.Equal(new FontFamily(CuiFontLibrary.BundledInterfaceFamily), retainedFont);
            Assert.NotEqual(palette.TideBase, retainedBackground);
            Assert.Equal(0d, Assert.IsType<double>(resources["CuiMotionDurationScale"]));

            CuiThemeResourceApplier.ApplyToResources(resources, palette, settings with { HighContrast = true });
            Assert.Equal(CuiTheme.Retro, resources["CuiTheme"]);
            Assert.Equal(new FontFamily(CuiFontLibrary.BundledInterfaceFamily), resources["CuiInterfaceFontFamily"]);
            foreach (var key in new[] { "CuiBackgroundBrush", "CuiPanelBrush", "CuiPanel2Brush", "CuiPopupSurfaceBrush" })
                Assert.Equal(255, Colour(resources, key).A);
            Contrast(Colour(resources, "CuiTextBrush"), Colour(resources, "CuiPanelBrush"), 7, "high contrast text");

            CuiThemeResourceApplier.ApplyToResources(resources, palette, settings);
            Assert.Equal(retainedBackground, Colour(resources, "CuiBackgroundBrush"));
            Assert.Equal(retainedFont, resources["CuiInterfaceFontFamily"]);
            Assert.Equal(75, settings.Brightness);
            Assert.Equal(25, settings.ColourContrast);
        }
    }

    [Fact]
    public async Task Global_and_scoped_retro_fonts_honour_accessibility_choices_without_changing_code_typography()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            foreach (var theme in new[] { CuiTheme.Retro, CuiTheme.Professional, CuiTheme.Glow })
            foreach (var fontOverride in new string?[] { null, "Montserrat", "serif" })
            {
                var settings = new CuiAccessibilitySettings { InterfaceFontFamilyOverride = fontOverride };
                var palette = CuiSurfacePaletteCatalog.For("Home", CuiAppearance.Dark, theme, null);
                var scoped = new ResourceDictionary();
                CuiThemeResourceApplier.ApplyToResources(scoped, palette, settings);
                CuiThemeResourceApplier.Apply(palette, settings, appearanceOverride: CuiAppearance.Dark);
                // Only catalogue entries can become a live font. The preference
                // retains its requested name even when it is unavailable here.
                var expected = CuiTypography.ResolveInterfaceFontFamily(fontOverride);
                var face = CuiFontLibrary.TryResolve(fontOverride, out var chosen)
                    ? chosen : new FontFamily(CuiFontLibrary.BundledInterfaceFamily);
                foreach (var resources in new[] { scoped, Application.Current!.Resources })
                {
                    Assert.Equal(face, resources["CuiInterfaceFontFamily"]);
                    Assert.Equal(expected, resources["CuiFontFamilyInterface"]);
                    Assert.Equal(CuiTypography.CodeFontFamily, resources["CuiFontFamilyCode"]);
                }
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Rendered_retro_chrome_switches_without_recreating_fields_or_restyling_authored_content()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(() =>
        {
            var output = Environment.GetEnvironmentVariable("CUI_PRESET_SCREENSHOT_DIR");
            if (output is not null) Directory.CreateDirectory(output);
            var preferences = new Preferences();
            using var context = new CuiThemePreferenceContext(preferences);
            var registry = new CuiControlRegistry();
            var authored = new TextBlock { Text = "Authored document: retained serif and colour.",
                FontFamily = new FontFamily("serif"), FontSize = 16, Foreground = Brushes.DarkBlue,
                Background = Brushes.White, Margin = new Thickness(12) };
            registry.RegisterObjectRenderer("Document", _ => authored);
            using var loader = new CuiControlLoader(registry);
            loader.SetThemePreferenceContext(context);
            var loaded = loader.LoadMarkup("""
                <Page Background="{Resource CuiShellMaterial}">
                  <Container Type="Grid" RowSizes="Auto 1fr" Padding="24" CellGap="20">
                    <Container Type="Horizontal Stack" Spacing="16">
                      <Text Text="9to1 · Retro" FontSize="24"/>
                      <Button ID="action" Content="Open project" AccentRole="Primary"/>
                      <Button Content="Settings"/>
                      <Button Content="Unavailable" IsEnabled="false"/>
                    </Container>
                    <Container Type="Grid" Row="1" ColumnSizes="210 1fr" CellGap="20">
                      <Container Type="Vertical Stack" Spacing="14" Padding="18" Background="{Resource CuiSurfaceMaterial}">
                        <Text Text="Workspace" FontSize="18"/>
                        <Button Content="Recent projects"/>
                        <Button Content="Files"/>
                        <Text Text="Saved work remains available" TextWrapping="Wrap" Foreground="{Resource CuiMutedBrush}"/>
                      </Container>
                      <Container Type="Vertical Stack" Column="1" Spacing="16" Padding="22" Background="{Resource CuiFloatingSurfaceMaterial}">
                        <Text Text="Amber Console" FontSize="24"/>
                        <Text Text="Interface material and app accent stay separate." TextWrapping="Wrap" Foreground="{Resource CuiTextSoftBrush}"/>
                        <Input ID="name" Type="Text" Value="Draft project"/>
                        <Text ID="explicit" Text="Explicit authored monospace stays explicit." FontFamily="monospace"/>
                        <Object Type="Document"/>
                        <Container Type="Horizontal Stack" Spacing="12">
                          <Button Content="Primary" AccentRole="Primary"/>
                          <Button Content="Secondary"/>
                        </Container>
                      </Container>
                    </Container>
                  </Container>
                </Page>
                """);
            Assert.Empty(loaded.Diagnostics);
            Assert.NotNull(loaded.Root);
            var root = loaded.Root!;
            var window = new Window { Width = 1000, Height = 560, Content = root };
            try
            {
                window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                var field = root.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "name");
                var button = root.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "action");
                var explicitLabel = root.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Name == "explicit");
                field.Focus(); field.SelectAll(); window.KeyTextInput("Unsaved project title");
                field.SelectionStart = 2; field.SelectionEnd = 7;
                var selection = (field.SelectionStart, field.SelectionEnd, field.CaretIndex);
                var clicked = 0; button.Click += (_, _) => ++clicked;
                foreach (var appearance in Enum.GetValues<CuiAppearance>())
                {
                    preferences.Publish(preferences.Current with { Name = "Retro", Appearance = appearance });
                    window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
                    Assert.Same(root, window.Content);
                    Assert.Same(field, root.GetVisualDescendants().OfType<TextBox>().Single());
                    Assert.Equal("Unsaved project title", field.Text);
                    Assert.Equal(selection, (field.SelectionStart, field.SelectionEnd, field.CaretIndex));
                    Assert.Equal(new FontFamily(CuiFontLibrary.BundledInterfaceFamily), button.FontFamily);
                    Assert.Equal("monospace", explicitLabel.FontFamily.Name);
                    Assert.Equal("serif", authored.FontFamily.Name);
                    Assert.Same(Brushes.DarkBlue, authored.Foreground);
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    if (output is not null) frame.Save(Path.Combine(output, $"Retro-{appearance}.png"));
                }
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
                Assert.NotNull(point);
                window.MouseMove(point.Value); window.MouseDown(point.Value, MouseButton.Left);
                window.MouseUp(point.Value, MouseButton.Left);
                Assert.Equal(1, clicked);
                preferences.Publish(preferences.Current with { Name = "Professional" });
                Assert.Equal(new FontFamily(CuiFontLibrary.BundledInterfaceFamily), button.FontFamily);
                Assert.Equal("Unsaved project title", field.Text);
                Assert.Equal("serif", authored.FontFamily.Name);
                preferences.Publish(preferences.Current with { Name = "Retro", Accessibility = new() { InterfaceFontFamilyOverride = "Montserrat" } });
                Assert.Equal(new FontFamily(CuiFontLibrary.BundledInterfaceFamily), button.FontFamily);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    private static Color Colour(ResourceDictionary resources, string key) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(resources[key]).Color;

    private static void Contrast(Color foreground, Color background, double minimum, string context) =>
        Assert.True(CuiContrast.Ratio(foreground, background) >= minimum,
            $"{context}: {CuiContrast.Ratio(foreground, background):F3} < {minimum}");

    private sealed class Preferences : ICuiThemePreferenceSource
    {
        public CuiThemePreferenceSnapshot Current { get; private set; } =
            new("Professional", 1, "account:retro-test", false, CuiAccessibilitySettings.Default, CuiAppearance.Dark);
        public event EventHandler? Changed;
        public void Publish(CuiThemePreferenceSnapshot snapshot)
        {
            Current = snapshot with { Revision = Current.Revision + 1 };
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
